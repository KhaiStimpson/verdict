using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>
/// One architecture-matched worker process plus its pipe connection, for the lifetime of an
/// open dump (PLAN.md §2.2: ClrMD must run in a process matching the dump's bitness, so the
/// architecture is sniffed from the minidump header before anything is launched).
/// </summary>
public sealed class WorkerSession : IAsyncDisposable
{
    /// <summary>The stage of the <c>debug.event</c> sent when a worker outlives its dump.</summary>
    public const string StillRunningStage = "worker still running";

    private static readonly TimeSpan ExitPatience = TimeSpan.FromSeconds(5);

    private readonly Process _process;
    private readonly Action<string, JsonElement?> _onNotification;
    private volatile bool _disposing;

    private WorkerSession(Process process, RpcConnection connection, DumpArchitecture architecture, Action<string, JsonElement?> onNotification)
    {
        _process = process;
        _onNotification = onNotification;
        Connection = connection;
        Architecture = architecture;
        process.Exited += (_, _) =>
        {
            if (_disposing)
            {
                return;
            }

            int exitCode;
            try { exitCode = process.ExitCode; }
            catch (InvalidOperationException) { return; } // Dispose may race the exit callback.
            if (!_disposing)
            {
                onNotification("worker.status", ContractJson.ToElement(new WorkerStatus(WorkerState.Exited,
                    architecture.ToString(), null, $"Worker exited unexpectedly (exit code {exitCode}).")));
            }
        };
        process.EnableRaisingEvents = true;
    }

    public RpcConnection Connection { get; }

    public DumpArchitecture Architecture { get; }

    public int ProcessId => _process.Id;

    public DumpMetadata? Metadata { get; private set; }

    public bool HasExited => _process.HasExited;

    public static async Task<WorkerSession> StartAsync(
        string dumpPath,
        Action<string, JsonElement?> onNotification,
        CancellationToken ct = default)
    {
        DumpArchitecture architecture = MinidumpArchitectureSniffer.Sniff(dumpPath);
        string pipeName = $"DumpDebugger-{Guid.NewGuid():N}";
        Process process = WorkerLauncher.Launch(architecture, pipeName);

        try
        {
            NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(15_000, ct).ConfigureAwait(false);
            RpcConnection connection = new(pipe);
            connection.NotificationReceived += onNotification;
            connection.Start();
            return new WorkerSession(process, connection, architecture, onNotification);
        }
        catch
        {
            await StopAsync(process, KillTree).ConfigureAwait(false);
            process.Dispose();
            throw;
        }
    }

    public async Task<DumpMetadata> OpenDumpAsync(string dumpPath, CancellationToken ct = default, bool allowSymbolServer = false, SymbolSettings? symbols = null)
    {
        Metadata = await Connection.CallAsync<DumpMetadata>("dump.open", new WorkerOpenParams(dumpPath, allowSymbolServer, symbols?.SymbolPaths, symbols?.SourcePaths), ct).ConfigureAwait(false)
            ?? throw new IOException("Worker returned no metadata for dump.open.");
        return Metadata;
    }

    /// <summary>Ends the worker process. Tests replace it to make that fail.</summary>
    internal Action<Process> Kill { get; set; } = KillTree;

    /// <summary>Never throws because of the worker: closing a dump must not stop the next one from opening.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposing = true;
        try
        {
            await Connection.DisposeAsync().ConfigureAwait(false);
            if (await StopAsync(_process, Kill).ConfigureAwait(false) is { } problem)
            {
                _onNotification("debug.event", ContractJson.ToElement(new DebugNotification("host", StillRunningStage, problem, true)));
            }
        }
        finally
        {
            _process.Dispose();
        }
    }

    private static void KillTree(Process process) => process.Kill(entireProcessTree: true);

    /// <summary>
    /// Kills the worker unless it has already exited, and waits for it to be gone: until then Windows keeps
    /// the dump open, so it can't be moved or deleted. With its pipe closed the worker is usually exiting by
    /// itself, and Windows can refuse to kill a process that is part-way through that.
    /// </summary>
    /// <returns>What to log when the worker is still running, or null when it is gone.</returns>
    private static async Task<string?> StopAsync(Process process, Action<Process> kill)
    {
        string problem = $"it didn't exit within {ExitPatience.TotalSeconds:0} seconds";
        try
        {
            if (!process.HasExited)
            {
                kill(process);
            }
        }
        catch (InvalidOperationException)
        {
            // It exited first.
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException)
        {
            problem = ex.Message;
        }

        try
        {
            // Not WaitForExitAsync: like HasExited it goes by the exit code, which is set before the files are closed.
            if (await Task.Run(() => process.WaitForExit(ExitPatience)).ConfigureAwait(false))
            {
                return null;
            }
        }
        catch (Win32Exception ex)
        {
            problem = ex.Message;
        }

        return $"Worker {process.Id} couldn't be stopped and is still running: {problem}";
    }
}
