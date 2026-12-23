using System.Text.Json;
using DumpDebugger.Analysis;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Locks;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Worker;

/// <summary>
/// Worker-side RPC methods (protocol v2). Long work (<c>analysis.run</c>) streams
/// <c>analysis.updated</c> snapshots and honours per-request cancellation; queries return
/// aggregated, paged results, never raw heap contents.
/// </summary>
public sealed class WorkerHandlers : IDisposable
{
    private DumpIndex? _index;

    public async Task<JsonElement?> HandleAsync(string method, JsonElement? @params, RpcCallContext context)
    {
        CancellationToken ct = context.Cancellation;
        switch (method)
        {
            case "dump.open":
                {
                    WorkerOpenParams request = Params<WorkerOpenParams>(@params);
                    string assemblyPath = typeof(DumpIndex).Assembly.Location;
                    await context.NotifyAsync("debug.event", new DebugNotification("worker", "build",
                        $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; Analysis DLL: {assemblyPath}; modified {File.GetLastWriteTimeUtc(assemblyPath):O}"));
                    // The online retry keeps the host's "Downloading" stage rather than regressing to "Loading dump".
                    await context.NotifyAsync("dump.progress", request.AllowSymbolServer
                        ? new ProgressNotification("Downloading matching DACs", 0.12, "Contacting the Microsoft symbol server…")
                        : new ProgressNotification("Loading dump", 0.1, request.Path));

                    // Release the previous DataTarget first: an x86 worker can't afford two views of a multi-GB dump.
                    _index?.Dispose();
                    _index = null;
                    DumpIndex index = await Task.Run(() => DumpIndex.OpenAsync(request.Path, request.AllowSymbolServer, async (stage, detail) =>
                    {
                        if (stage == "Downloading DAC")
                        {
                            await context.NotifyAsync("dump.progress", new ProgressNotification("Downloading matching DACs", 0.12, detail));
                        }

                        await context.NotifyAsync("debug.event", new DebugNotification("worker", stage, detail,
                            stage is "DAC resolution failed" or "DAC candidate failed" or "DAC cache entry rejected"));
                    }, ct, new SymbolSettings(request.SymbolPaths ?? [], request.SourcePaths ?? [])), ct);
                    _index = index;
                    return ContractJson.ToElement(index.Loaded.Metadata);
                }

            case "analysis.run":
                {
                    AnalysisRunParams p = ContractJson.FromElement<AnalysisRunParams>(@params) ?? new AnalysisRunParams();
                    DumpIndex index = RequireRuntime();
                    await context.NotifyAsync("debug.event", new DebugNotification("worker", "analysis runtime",
                        $"{index.Runtime.ClrInfo.Flavor} {index.Runtime.ClrInfo.Version} (primary of {index.Loaded.Runtimes.Count} loaded); managed threads: {index.Loaded.Metadata.PrimaryRuntime()?.ManagedThreadCount}"));
                    AnalysisPipeline pipeline = new(index, d => context.NotifyAsync("analysis.updated", d));
                    return ContractJson.ToElement(await pipeline.RunAsync(p.IncludeHeap, ct));
                }

            case "threads.groups":
                {
                    ThreadGroupsQuery q = Params<ThreadGroupsQuery>(@params);
                    (IReadOnlyList<ThreadRecord> threads, _) = await RequireRuntime().EnsureThreadsAsync(ct);
                    return ContractJson.ToElement(ThreadQueries.Groups(threads, q));
                }

            case "threads.get":
                {
                    ThreadQuery q = Params<ThreadQuery>(@params);
                    (IReadOnlyList<ThreadRecord> threads, LockModel locks) = await RequireRuntime().EnsureThreadsAsync(ct);
                    ThreadRecord thread = threads.FirstOrDefault(t => t.Id == q.Id)
                        ?? throw new RpcException(new RpcError(RpcError.InvalidParams, $"No thread #{q.Id} in this dump."));
                    return ContractJson.ToElement(ThreadQueries.Detail(thread, threads, locks));
                }

            case "locks.graph":
                {
                    WaitGraphQuery q = ContractJson.FromElement<WaitGraphQuery>(@params) ?? new WaitGraphQuery(false);
                    (IReadOnlyList<ThreadRecord> threads, LockModel locks) = await RequireRuntime().EnsureThreadsAsync(ct);
                    return ContractJson.ToElement(LockModelBuilder.ToGraph(locks, threads, q.CyclesOnly));
                }

            case "heap.summary":
                {
                    HeapModel heap = await RequireRuntime().EnsureHeapAsync(ct);
                    return ContractJson.ToElement(HeapQueries.Summary(heap));
                }

            case "heap.types":
                {
                    HeapTypesQuery q = Params<HeapTypesQuery>(@params);
                    HeapModel heap = await RequireRuntime().EnsureHeapAsync(ct);
                    return ContractJson.ToElement(HeapQueries.Types(heap, q));
                }

            case "heap.largeObjects":
                {
                    DumpIndex index = RequireRuntime();
                    if (index.LargeObjects is null)
                    {
                        ObjectExplorer explorer = await index.EnsureExplorerAsync(null, ct);
                        index.LargeObjects = await index.WithClrAsync(() => explorer.LargeObjects(), ct);
                    }

                    return ContractJson.ToElement(index.LargeObjects);
                }

            case "heap.instances":
                {
                    InstancesQuery q = Params<InstancesQuery>(@params);
                    ObjectExplorer explorer = await RequireRuntime().EnsureExplorerAsync(null, ct);
                    return ContractJson.ToElement(await RequireRuntime().WithClrAsync(() => explorer.Instances(q), ct));
                }

            case "objects.inspect":
                {
                    ObjectQuery q = Params<ObjectQuery>(@params);
                    ObjectExplorer explorer = await RequireRuntime().EnsureExplorerAsync(null, ct);
                    return ContractJson.ToElement(await RequireRuntime().WithClrAsync(() => explorer.Inspect(q), ct));
                }

            case "objects.referrers":
                {
                    ReferrersQuery q = Params<ReferrersQuery>(@params);
                    ObjectExplorer explorer = await RequireRuntime().EnsureExplorerAsync(null, ct);
                    return ContractJson.ToElement(await RequireRuntime().WithClrAsync(() => explorer.Referrers(q), ct));
                }

            case "objects.roots":
                {
                    RootsQuery q = Params<RootsQuery>(@params);
                    ObjectExplorer explorer = await RequireRuntime().EnsureExplorerAsync(null, ct);
                    return ContractJson.ToElement(await RequireRuntime().WithClrAsync(() => explorer.FindRoots(q, ct), ct));
                }

            case "async.stacks":
                {
                    DumpIndex index = RequireRuntime();
                    if (index.AsyncStacks is null)
                    {
                        ObjectExplorer explorer = await index.EnsureExplorerAsync(null, ct);
                        index.AsyncStacks = await index.WithClrAsync(() => AsyncStackWalker.Walk(index.Runtime, explorer.Index, ct), ct);
                    }

                    return ContractJson.ToElement(index.AsyncStacks);
                }

            case "snapshot.build":
                {
                    SnapshotParams p = Params<SnapshotParams>(@params);
                    DumpIndex index = RequireRuntime();
                    await index.EnsureThreadsAsync(ct);
                    await index.EnsureHeapAsync(ct);
                    ObjectExplorer explorer = await index.EnsureExplorerAsync(null, ct);
                    return ContractJson.ToElement(await index.WithClrAsync(() => SnapshotBuilder.Build(index, p.Diagnosis, explorer, ct), ct));
                }

            case "symbols.configure":
                {
                    SymbolSettings p = Params<SymbolSettings>(@params);
                    if (_index is { HasRuntime: true } index)
                    {
                        await index.ConfigureSymbolsAsync(p, ct);
                    }

                    return ContractJson.ToElement(new Ack());
                }

            case "symbols.modules":
                return ContractJson.ToElement(await RequireRuntime().SymbolModulesAsync(ct));

            case "source.snippet":
                {
                    SourceQuery q = Params<SourceQuery>(@params);
                    DumpIndex index = RequireRuntime();
                    return ContractJson.ToElement(await Task.Run(() => index.Sources.Snippet(q), ct));
                }

            default:
                throw new RpcException(new RpcError(RpcError.MethodNotFound, $"Worker has no method '{method}'."));
        }
    }

    private DumpIndex RequireRuntime()
    {
        if (_index is null)
        {
            throw new RpcException(new RpcError(RpcError.NoDumpOpen, "No dump is open."));
        }

        if (!_index.HasRuntime)
        {
            throw new RpcException(new RpcError(RpcError.NoDumpOpen, "The dump has no .NET runtime that could be loaded (DAC not found)."));
        }

        return _index;
    }

    private static T Params<T>(JsonElement? element) =>
        ContractJson.FromElement<T>(element)
        ?? throw new RpcException(new RpcError(RpcError.InvalidParams, $"Expected {typeof(T).Name} params."));

    public void Dispose() => _index?.Dispose();
}
