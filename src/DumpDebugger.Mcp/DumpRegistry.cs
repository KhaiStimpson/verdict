using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Session;
using ModelContextProtocol;

namespace DumpDebugger.Mcp;

/// <summary>A dump an agent can address: the one open in the app (<c>app</c>) or one it opened itself (<c>d1</c>, <c>d2</c>…).</summary>
public sealed record DumpHandle(string Id, DumpSession Session, bool IsApp);

/// <summary>
/// The dumps the MCP tools can see. The app's open dump is shared (same worker, no second copy
/// of the heap); dumps an agent opens by path get their own workers, capped so a runaway agent
/// can't fill the machine with multi-GB heaps. Nothing here is visible in the app's own UI.
/// </summary>
public sealed class DumpRegistry : IAsyncDisposable
{
    public const string AppId = "app";
    public const int MaxAgentDumps = 3;

    private readonly Func<DumpSession?> _appDump;
    private readonly Func<bool> _allowDacDownload;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<DumpHandle> _agent = [];
    private int _next;
    private int _closings;

    /// <param name="log">Told when a dump's worker couldn't be stopped.</param>
    public DumpRegistry(Func<DumpSession?> appDump, Func<bool>? allowDacDownload = null, Action<string>? log = null)
    {
        _appDump = appDump;
        _allowDacDownload = allowDacDownload ?? (() => false);
        _log = log;
    }

    public IReadOnlyList<DumpHandle> List()
    {
        List<DumpHandle> list = new();
        if (_appDump() is { } app)
        {
            list.Add(new DumpHandle(AppId, app, true));
        }

        List<DumpHandle>? dead = null;
        lock (_agent)
        {
            // A worker that crashed (out of memory on a huge heap, a ClrMD fault) leaves a session
            // nothing can query: drop it here so the id stops resolving and the path can be reopened.
            for (int i = _agent.Count - 1; i >= 0; i--)
            {
                if (_agent[i].Session.Worker.HasExited)
                {
                    (dead ??= []).Add(_agent[i]);
                    _agent.RemoveAt(i);
                }
            }

            list.AddRange(_agent);
        }

        if (dead is not null)
        {
            _ = CloseEachAsync(dead);
        }

        return list;
    }

    /// <summary>Closes each dump, whatever happens to the ones before it: nothing else would ever stop their workers.</summary>
    private async Task CloseEachAsync(IReadOnlyList<DumpHandle> handles)
    {
        foreach (DumpHandle handle in handles)
        {
            try
            {
                await handle.Session.DisposeAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // One dump that can't be closed must not keep the others open. It is logged.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _log?.Invoke($"Couldn't close {handle.Session.DumpPath}: {ex.Message}");
            }
        }
    }

    /// <summary>Agents' dumps stay out of the app's own UI, except in its log when a worker can't be stopped.</summary>
    private Task LogSurvivorAsync(string method, JsonElement? payload)
    {
        if (method == "debug.event" && ContractJson.FromElement<DebugNotification>(payload) is { Stage: WorkerSession.StillRunningStage } e)
        {
            _log?.Invoke(e.Detail);
        }

        return Task.CompletedTask;
    }

    /// <summary>Resolves a handle id or the path of an open dump. With no argument: the app's dump, else the only open one.</summary>
    public DumpHandle Resolve(string? dump)
    {
        IReadOnlyList<DumpHandle> open = List();
        if (string.IsNullOrWhiteSpace(dump))
        {
            return open.FirstOrDefault(h => h.IsApp)
                ?? (open.Count == 1 ? open[0] : null)
                ?? throw new McpException(open.Count == 0
                    ? "No dump is open. Open one in the Sagaro Verdict app, or call open_dump with the path to a .dmp file."
                    : $"Several dumps are open and none is the app's; pass `dump` as one of: {string.Join(", ", open.Select(h => h.Id))}.");
        }

        string id = dump.Trim();
        return open.FirstOrDefault(h => string.Equals(h.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? open.FirstOrDefault(h => IsPath(id) && h.Session.IsFor(id))
            ?? throw new McpException(open.Count == 0
                ? $"No dump '{id}' is open (nothing is). Call open_dump with the path to a .dmp file."
                : $"No dump '{id}' is open. Open dumps: {string.Join(", ", open.Select(h => $"{h.Id} ({Path.GetFileName(h.Session.DumpPath)})"))}.");
    }

    public async Task<DumpHandle> OpenAsync(string path, CancellationToken ct)
    {
        if (!IsPath(path) || !File.Exists(path))
        {
            throw new McpException($"File not found: {path}. Pass the full path to a .dmp file on this machine.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (List().FirstOrDefault(h => h.Session.IsFor(path)) is { } existing)
            {
                return existing;
            }

            int count;
            int closings;
            lock (_agent)
            {
                count = _agent.Count;
                closings = _closings;
            }

            if (count >= MaxAgentDumps)
            {
                throw new McpException($"{MaxAgentDumps} dumps are already open ({string.Join(", ", List().Where(h => !h.IsApp).Select(h => h.Id))}). Close one with close_dump first.");
            }

            DumpSession session;
            try
            {
                session = await DumpSession.OpenAsync(path, new DumpSessionHooks(
                    Notify: LogSurvivorAsync,
                    RequestDacDownload: (_, _) => Task.FromResult(_allowDacDownload())), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is RpcException or IOException or InvalidOperationException or NotSupportedException or InvalidDataException)
            {
                throw new McpException($"Could not open {path}: {ex.Message}");
            }

            DumpHandle handle = new($"d{++_next}", session, false);
            lock (_agent)
            {
                if (closings == _closings)
                {
                    _agent.Add(handle);
                    return handle;
                }
            }

            // CloseAllAsync ran while this dump was opening, so nothing would ever close its worker.
            await session.DisposeAsync().ConfigureAwait(false);
            throw new McpException($"The MCP server was turned off while {path} was opening.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseAsync(string dump)
    {
        DumpHandle handle = Resolve(dump);
        if (handle.IsApp)
        {
            throw new McpException("That dump is open in the Sagaro Verdict app and stays under the user's control; it can't be closed from here.");
        }

        lock (_agent)
        {
            _agent.Remove(handle);
        }

        await handle.Session.DisposeAsync().ConfigureAwait(false);
    }

    public async Task CloseAllAsync()
    {
        DumpHandle[] all;
        lock (_agent)
        {
            _closings++;
            all = [.. _agent];
            _agent.Clear();
        }

        await CloseEachAsync(all).ConfigureAwait(false);
    }

    private static bool IsPath(string value)
    {
        try
        {
            return Path.IsPathFullyQualified(value);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync() => new(CloseAllAsync());
}
