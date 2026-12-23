using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>Drives <see cref="HostRpcServer"/> exactly as the WebView2 page does: JSON in, JSON out.</summary>
internal sealed class BridgeHarness : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RpcMessage>> _responses = new();
    private int _next;

    public BridgeHarness(HostRpcServerOptions? options = null)
    {
        Platform = new HeadlessPlatform();
        Server = new HostRpcServer(Platform, json =>
        {
            RpcMessage message = JsonSerializer.Deserialize<RpcMessage>(json, ContractJson.Options)!;
            if (message.IsResponse)
            {
                _responses.GetOrAdd(message.Id!, _ => new()).TrySetResult(message);
            }
            else if (message.IsNotification)
            {
                Notifications.Enqueue(message);
            }

            return Task.CompletedTask;
        }, options);
    }

    public HeadlessPlatform Platform { get; }

    public HostRpcServer Server { get; }

    public ConcurrentQueue<RpcMessage> Notifications { get; } = new();

    public async Task<JsonElement> CallAsync(string method, object? @params = null, TimeSpan? timeout = null)
    {
        string id = $"t{Interlocked.Increment(ref _next)}";
        TaskCompletionSource<RpcMessage> tcs = _responses.GetOrAdd(id, _ => new());
        string json = JsonSerializer.Serialize(new { id, method, @params = @params ?? new { } }, ContractJson.Options);
        await Server.HandleWebMessageAsync(json);
        RpcMessage response = await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(120));
        if (response.Error is not null)
        {
            throw new RpcException(response.Error);
        }

        return response.Result ?? default;
    }

    public async Task<T> CallAsync<T>(string method, object? @params = null, TimeSpan? timeout = null) =>
        ContractJson.FromElement<T>(await CallAsync(method, @params, timeout))!;

    public ValueTask DisposeAsync() => Server.DisposeAsync();
}

[Collection(WorkspaceCollection.Name)]
public class HostBridgeTests
{
    [Fact]
    public async Task Unexpected_worker_exit_is_reported_with_an_exit_code()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        TaskCompletionSource<WorkerStatus> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WorkerSession session = await WorkerSession.StartAsync(dump, (method, payload) =>
        {
            if (method == "worker.status" && ContractJson.FromElement<Core.Contracts.WorkerStatus>(payload) is { } status)
            {
                exited.TrySetResult(status);
            }
        });
        using Process process = System.Diagnostics.Process.GetProcessById(session.ProcessId);
        process.Kill();
        WorkerStatus notification = await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Core.Contracts.WorkerState.Exited, notification.State);
        Assert.Contains("exit code", notification.Message);
    }

    [Fact]
    public async Task The_consent_reload_replaces_the_open_index_in_the_same_worker()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        ConcurrentQueue<DebugNotification> events = new();
        await using WorkerSession session = await WorkerSession.StartAsync(dump, (method, payload) =>
        {
            if (method == "debug.event" && ContractJson.FromElement<Core.Contracts.DebugNotification>(payload) is { } e)
            {
                events.Enqueue(e);
            }
        });

        DumpMetadata offline = await session.OpenDumpAsync(dump);
        // The local runtime-folder DAC is ClrMD's first candidate, so allowing downloads makes no request here.
        DumpMetadata online = await session.OpenDumpAsync(dump, default, allowSymbolServer: true);

        Assert.Equal(offline.RuntimeIdentity(), online.RuntimeIdentity());
        Assert.Equal(Core.Dump.DacResolutionTier.LocalMachine, online.PrimaryRuntime()!.DacTier);
        Assert.Contains(events, e => e.Stage == "Opening dump" && e.Detail.Contains("msdl.microsoft.com allowed"));
        Assert.DoesNotContain(events, e => e.Stage == "Downloading DAC");
        ThreadGroupsResult? groups = await session.Connection.CallAsync<Core.Contracts.ThreadGroupsResult>("threads.groups", new Core.Contracts.ThreadGroupsQuery(Core.Contracts.ThreadGrouping.Flat, Core.Contracts.ThreadStateFilter.All, null));
        Assert.True(groups!.TotalThreads >= 3);
    }

    [Fact]
    public async Task Opens_the_deadlock_fixture_and_lists_its_threads_through_the_bridge()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        await using BridgeHarness bridge = new();

        DumpOpened opened = await bridge.CallAsync<Core.Contracts.DumpOpened>("dump.open", new { path = dump });
        Assert.Equal(Core.Dump.DumpArchitecture.X64, opened.Metadata.Architecture);
        Assert.Contains(bridge.Notifications, n => n.Method == "debug.event"
            && ContractJson.FromElement<Core.Contracts.DebugNotification>(n.Params) is { Source: "worker", Stage: "build" });
        Assert.Contains(bridge.Notifications, n => n.Method == "debug.event"
            && ContractJson.FromElement<Core.Contracts.DebugNotification>(n.Params) is { Source: "host", Stage: "runtime lookup" });

        ThreadGroupsResult groups = await bridge.CallAsync<Core.Contracts.ThreadGroupsResult>("threads.groups", new { groupBy = "flat", state = "all" });
        Assert.True(groups.TotalThreads >= 3);
    }

    [Fact]
    public async Task Worker_methods_fail_cleanly_before_a_dump_is_open()
    {
        await using BridgeHarness bridge = new();
        RpcException ex = await Assert.ThrowsAsync<RpcException>(() => bridge.CallAsync("threads.groups", new { groupBy = "stack", state = "all" }));
        Assert.Equal(RpcError.NoDumpOpen, ex.Error.Code);
    }

    [Fact]
    public async Task Unknown_methods_are_rejected()
    {
        await using BridgeHarness bridge = new();
        RpcException ex = await Assert.ThrowsAsync<RpcException>(() => bridge.CallAsync("nope.nothing"));
        Assert.Equal(RpcError.MethodNotFound, ex.Error.Code);
    }
}
