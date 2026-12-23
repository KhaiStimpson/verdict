using System.ComponentModel;
using System.Diagnostics;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Mcp;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>Closing a dump when Windows refuses to kill its worker, and a worker nobody connects to.</summary>
[Collection(WorkspaceCollection.Name)]
public class WorkerShutdownTests
{
    public static TheoryData<Exception> Refusals => new()
    {
        new Win32Exception(5),
        new AggregateException(new Win32Exception(5)),
    };

    [Theory]
    [MemberData(nameof(Refusals), DisableDiscoveryEnumeration = true)]
    public async Task The_next_dump_opens_when_the_last_worker_could_not_be_killed(Exception refusal)
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        await using BridgeHarness bridge = new();
        await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
        using Process worker = Process.GetProcessById(bridge.Server.Session!.ProcessId);
        bridge.Server.Session.Kill = _ => throw refusal;

        DumpOpened next = await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });

        Assert.Equal(dump, next.Metadata.DumpPath);
        // Its pipe is closed, so it ends by itself, and there is nothing to log.
        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.DoesNotContain(bridge.Notifications, IsStillRunning);
    }

    [Fact]
    public async Task A_closed_dump_can_be_moved_or_deleted_at_once()
    {
        using TempDirectory dir = new();
        string dump = Path.Combine(dir.Path, "closed.dmp");
        File.Copy(await FixtureDumps.GetAsync("deadlock"), dump);
        WorkerSession session = await WorkerSession.StartAsync(dump, (_, _) => { });
        await session.OpenDumpAsync(dump);

        // Windows ends a process some time after it is told to, more so on a busy machine.
        using Process worker = Process.GetProcessById(session.ProcessId);
        NativeSuspend.Suspend(worker); // so that it doesn't end by itself first
        Task killed = Task.CompletedTask;
        session.Kill = _ => killed = Task.Delay(500).ContinueWith(_ => worker.Kill(), TaskScheduler.Default);

        try
        {
            await session.DisposeAsync();

            using FileStream alone = File.Open(dump, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            await killed;
            await worker.WaitForExitAsync();
        }
    }

    [Fact]
    public async Task Shutting_down_while_a_request_finishes_still_closes_the_dump()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        BridgeHarness bridge = new();
        await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
        using Process worker = Process.GetProcessById(bridge.Server.Session!.ProcessId);
        FinishTogether requests = new();
        bridge.Server.Mcp = requests;
        Task first = bridge.CallAsync("mcp.regenerateToken");
        Task second = bridge.CallAsync("mcp.regenerateToken");

        // On the pool, where cancelling the first request finishes the second before it returns.
        await Task.Run(async () => await bridge.DisposeAsync());

        await Task.WhenAll(first, second);
        Assert.Null(bridge.Server.CurrentDump);
        Assert.True(worker.HasExited);
    }

    [Fact]
    public async Task Turning_off_mcp_closes_every_dump_and_logs_a_worker_that_survives()
    {
        List<string> log = [];
        await using DumpRegistry registry = new(() => null, log: log.Add);
        DumpHandle first = await registry.OpenAsync(await FixtureDumps.GetAsync("deadlock"), CancellationToken.None);
        DumpHandle second = await registry.OpenAsync(await FixtureDumps.GetAsync("threadpool"), CancellationToken.None);
        using Process stuck = Process.GetProcessById(first.Session.Worker.ProcessId);
        using Process other = Process.GetProcessById(second.Session.Worker.ProcessId);
        first.Session.Worker.Kill = _ => throw new Win32Exception(5);

        NativeSuspend.Suspend(stuck); // it can't see its pipe close, so it doesn't exit either
        try
        {
            await registry.CloseAllAsync();

            await other.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(stuck.HasExited);
            Assert.StartsWith($"Worker {stuck.Id} couldn't be stopped and is still running: ", Assert.Single(log));
        }
        finally
        {
            stuck.Kill();
        }
    }

    [Fact]
    public async Task A_worker_nobody_connects_to_exits_by_itself()
    {
        ProcessStartInfo start = new(WorkerLauncher.FindWorkerExecutable(DumpArchitecture.X64))
        {
            ArgumentList = { $"DumpDebugger-{Guid.NewGuid():N}", "1" },
            CreateNoWindow = true,
        };
        using Process worker = Process.Start(start)!;
        try
        {
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, worker.ExitCode);
        }
        finally
        {
            worker.Kill();
        }
    }

    /// <summary>Cancelling any of its calls finishes all of them.</summary>
    private sealed class FinishTogether : IMcpControl
    {
        private readonly TaskCompletionSource<McpStatus> _done = new();

        public McpStatus Status { get; } = new(true, true, true, 0, "", "", false, null);

        public Task<McpStatus> ConfigureAsync(McpSettingsParams settings, CancellationToken ct) => throw new NotSupportedException();

        public Task<McpStatus> RegenerateTokenAsync(CancellationToken ct)
        {
            ct.Register(() => _done.TrySetResult(Status));
            return _done.Task;
        }
    }

    private static bool IsStillRunning(RpcMessage message) =>
        message.Method == "debug.event" && ContractJson.FromElement<DebugNotification>(message.Params)!.Stage == WorkerSession.StillRunningStage;
}

internal static class NativeSuspend
{
    public static void Suspend(Process process) => Assert.Equal(0, NtSuspendProcess(process.Handle));

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint process);
}
