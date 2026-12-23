using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>
/// Compares two dumps from their snapshots. A dump that is open contributes its own snapshot;
/// one that isn't uses its cached snapshot, or is analyzed once by a temporary worker and its
/// snapshot cached, so from then on it compares without being reopened.
/// </summary>
public static class DumpComparer
{
    public static async Task<CompareResult> CompareAsync(
        string baselinePath,
        string currentPath,
        IReadOnlyList<DumpSession> open,
        Func<string, Task>? onAnalyzing,
        SymbolSettings? symbols,
        CancellationToken ct)
    {
        HeapSnapshot a = await LoadOrBuildSnapshotAsync(baselinePath, open, onAnalyzing, symbols, ct).ConfigureAwait(false);
        HeapSnapshot b = await LoadOrBuildSnapshotAsync(currentPath, open, onAnalyzing, symbols, ct).ConfigureAwait(false);
        return CompareEngine.Compare(a, b, bIsOpen: open.Any(s => s.IsFor(currentPath)), aIsOpen: open.Any(s => s.IsFor(baselinePath)));
    }

    private static async Task<HeapSnapshot> LoadOrBuildSnapshotAsync(string path, IReadOnlyList<DumpSession> open, Func<string, Task>? onAnalyzing, SymbolSettings? symbols, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            throw new RpcException(new RpcError(RpcError.InvalidParams, $"File not found: {path}"));
        }

        if (open.FirstOrDefault(s => s.IsFor(path)) is { } session)
        {
            return await session.GetSnapshotAsync(ct).ConfigureAwait(false);
        }

        MinidumpArchitectureSniffer.Sniff(path); // throws for anything but a dump, before a sidecar folder appears beside it
        Workspace workspace = Workspace.For(path);
        if (workspace.TryLoadSnapshot() is { } cached)
        {
            return cached;
        }

        // Not open and never snapshotted: analyze it once with a temporary worker, cache diagnosis + snapshot.
        if (onAnalyzing is not null)
        {
            await onAnalyzing(path).ConfigureAwait(false);
        }

        await using WorkerSession temp = await WorkerSession.StartAsync(path, (_, _) => { }, ct).ConfigureAwait(false);
        string identity = (await temp.OpenDumpAsync(path, ct, symbols: symbols).ConfigureAwait(false)).RuntimeIdentity();
        Diagnosis diag = workspace.TryLoadDiagnosis(identity)
                   ?? await temp.Connection.CallAsync<Diagnosis>("analysis.run", new AnalysisRunParams(), ct).ConfigureAwait(false)
                   ?? throw new RpcException(new RpcError(RpcError.InternalError, "Analysis returned nothing."));
        TryCache(() => workspace.SaveDiagnosis(diag, identity));
        HeapSnapshot snapshot = await temp.Connection.CallAsync<HeapSnapshot>("snapshot.build", new SnapshotParams(diag), ct).ConfigureAwait(false)
                       ?? throw new RpcException(new RpcError(RpcError.InternalError, "Snapshot returned nothing."));
        TryCache(() => workspace.SaveSnapshot(snapshot, identity));
        return snapshot;
    }

    /// <summary>A full disk or a locked sidecar only costs the cache; the comparison itself is good.</summary>
    private static void TryCache(Action save)
    {
        try
        {
            save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
