using System.Diagnostics;
using DumpDebugger.Analysis.Findings;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Locks;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis;

/// <summary>
/// Runs analysis as named stages and publishes a full <see cref="Diagnosis"/> snapshot after
/// each one (and periodically during the heap walk). Thread and lock findings, which decide
/// most hangs, arrive within seconds; heap-based analyzers stream in after.
/// </summary>
public sealed class AnalysisPipeline
{
    private readonly DumpIndex _index;
    private readonly Func<Diagnosis, Task> _publish;
    private readonly List<IFindingAnalyzer> _analyzers;
    private readonly Dictionary<string, AnalysisStage> _stages = new();
    private readonly List<string> _stageOrder = [];
    private readonly List<AnalyzerResult> _results = [];
    private readonly Stopwatch _clock = new();
    private readonly TimeProvider _time;
    private AnalysisContext? _context;
    private HeapOverview? _overview;
    private ThreadPoolStats? _pool;

    public AnalysisPipeline(DumpIndex index, Func<Diagnosis, Task> publish, IEnumerable<IFindingAnalyzer>? analyzers = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _index = index;
        _publish = publish;
        _analyzers = (analyzers ?? AnalyzerCatalog.All).ToList();
    }

    public async Task<Diagnosis> RunAsync(bool includeHeap, CancellationToken ct)
    {
        _clock.Start();
        DacResolutionTier? dacTier = _index.Loaded.Metadata.PrimaryRuntime()?.DacTier;
        SetStage("runtime", "Matched runtime & resolved DAC", StageStatus.Done, _index.OpenSeconds, DacLabel(dacTier));
        SetStage("threads", "Reading threads & stacks", StageStatus.Running);
        SetStage("locks", "Locks & wait-for graph", StageStatus.Pending);
        if (includeHeap)
        {
            SetStage("heap", "Walking the heap", StageStatus.Pending);
            SetStage("objects", "Large-object identification", StageStatus.Pending);
            SetStage("analyzers", "Thread-pool, async & exception analyzers", StageStatus.Pending);
        }

        await PublishAsync(false).ConfigureAwait(false);

        // Threads & locks.
        double t0 = _clock.Elapsed.TotalSeconds;
        (IReadOnlyList<ThreadRecord> threads, LockModel locks) = await _index.EnsureThreadsAsync(ct).ConfigureAwait(false);
        SetStage("threads", $"Read {Plural(threads.Count, "thread")} & stacks", StageStatus.Done, _clock.Elapsed.TotalSeconds - t0);
        int cycles = locks.Cycles.Count;
        int contended = locks.Locks.Values.Count(l => l.Waiters.Count > 0);
        SetStage("locks", "Locks & wait-for graph", StageStatus.Done, 0,
            cycles > 0 ? $"{Plural(cycles, "cycle")} found" : contended > 0 ? $"{Plural(contended, "contended lock")}" : "no contention",
            tone: cycles > 0 ? Tone.Critical : Tone.Neutral);

        _overview = await _index.WithClrAsync(() => HeapWalker.QuickOverview(_index.Runtime.Heap), ct).ConfigureAwait(false);
        _pool = await _index.WithClrAsync(() => ThreadPoolInspector.Read(_index.Runtime), ct).ConfigureAwait(false);
        IReadOnlyDictionary<int, MinidumpHeader.ThreadTime> threadTimes = MinidumpHeader.ReadThreadTimes(_index.Loaded.Metadata.DumpPath);
        _context = new AnalysisContext { Runtime = _index.Runtime, Threads = threads, Locks = locks, Metadata = _index.Loaded.Metadata, Pool = _pool, ThreadTimes = threadTimes };
        await _index.WithClrAsync(() =>
        {
            RunAnalyzers(AnalyzerStage.Threads);
            return 0;
        }, ct).ConfigureAwait(false);
        await PublishAsync(false).ConfigureAwait(false);

        if (includeHeap)
        {
            HeapModel heap = await WalkHeapAsync(locks, ct).ConfigureAwait(false);
            _overview = heap.Overview;
            await IdentifyLargeObjectsAsync(ct).ConfigureAwait(false);
            _context = new AnalysisContext
            {
                Runtime = _index.Runtime,
                Threads = threads,
                Locks = locks,
                Heap = heap,
                Explorer = _index.Explorer,
                LargeObjects = _index.LargeObjects,
                Metadata = _index.Loaded.Metadata,
                Pool = _pool,
                AsyncStacks = _index.AsyncStacks,
                InFlight = _index.InFlight,
                ThreadTimes = threadTimes,
            };

            double ta = _clock.Elapsed.TotalSeconds;
            SetStage("analyzers", "Thread-pool, async & exception analyzers", StageStatus.Running);
            await PublishAsync(false).ConfigureAwait(false);
            await _index.WithClrAsync(() =>
            {
                RunAnalyzers(AnalyzerStage.Heap);
                return 0;
            }, ct).ConfigureAwait(false);
            SetStage("analyzers", "Thread-pool, async & exception analyzers", StageStatus.Done, _clock.Elapsed.TotalSeconds - ta,
                $"{Plural(_analyzers.Count, "analyzer")} ran");

        }

        return await PublishAsync(true).ConfigureAwait(false);
    }

    private async Task<HeapModel> WalkHeapAsync(LockModel locks, CancellationToken ct)
    {
        double th = _clock.Elapsed.TotalSeconds;
        SetStage("heap", "Walking the heap", StageStatus.Running, null, null, 0);
        await PublishAsync(false).ConfigureAwait(false);

        HashSet<ulong> unnamed = locks.Locks.Values.Where(l => !l.Named).Select(l => l.Address).ToHashSet();
        Stopwatch lastPublish = Stopwatch.StartNew();
        Dictionary<ulong, string> names = [];
        HeapModel heap = await _index.WalkHeapAsync(() => HeapWalker.Walk(_index.Runtime, unnamed, (done, total) =>
        {
            SetStage("heap", "Walking the heap", StageStatus.Running, _clock.Elapsed.TotalSeconds - th,
                $"{Bytes(done)} / {Bytes(total)}", total == 0 ? 1 : (double)done / total);
            if (lastPublish.ElapsedMilliseconds > 300)
            {
                lastPublish.Restart();
                _ = PublishAsync(false);
            }
        }, ct, out names), ct).ConfigureAwait(false);

        LockModelBuilder.ApplyHeapNames(locks, names);
        SetStage("heap", "Walked the heap", StageStatus.Done, _clock.Elapsed.TotalSeconds - th,
            $"{Bytes(heap.Overview.TotalBytes)} · {Count(heap.Overview.ObjectCount)} objects", 1);
        return heap;
    }

    /// <summary>
    /// Builds the reference index (which the object explorer and root paths reuse) and names
    /// the largest objects by their owners. Last, because nothing in the verdict depends on it.
    /// </summary>
    private async Task IdentifyLargeObjectsAsync(CancellationToken ct)
    {
        double t0 = _clock.Elapsed.TotalSeconds;
        SetStage("objects", "Large-object identification", StageStatus.Running, 0, null, 0);
        await PublishAsync(false).ConfigureAwait(false);
        Stopwatch lastPublish = Stopwatch.StartNew();
        ObjectExplorer explorer = await _index.EnsureExplorerAsync((label, fraction) =>
        {
            SetStage("objects", "Large-object identification", StageStatus.Running, _clock.Elapsed.TotalSeconds - t0, label.ToLowerInvariant(), fraction);
            if (lastPublish.ElapsedMilliseconds > 300)
            {
                lastPublish.Restart();
                _ = PublishAsync(false);
            }
        }, ct).ConfigureAwait(false);
        _index.LargeObjects = await _index.WithClrAsync(() =>
        {
            // Warm the root and static-field maps now, so the first "why is it alive?" is instant.
            explorer.Roots();
            Dictionary<ulong, string> statics = explorer.Statics();

            // Locks held through a static field (common for app-wide gates) get named here.
            LockModelBuilder.ApplyHeapNames(_index.Locks!, _index.Locks!.Locks.Keys.Where(statics.ContainsKey).ToDictionary(a => a, a => statics[a]));
            _index.AsyncStacks = AsyncStackWalker.Walk(_index.Runtime, explorer.Index, ct);
            _index.InFlight = InFlightCensusReader.Read(_index.Runtime, explorer.Index, ct);
            return explorer.LargeObjects();
        }, ct).ConfigureAwait(false);
        SetStage("objects", "Large-object identification", StageStatus.Done, _clock.Elapsed.TotalSeconds - t0,
            $"{Plural(_index.LargeObjects.Count, "large object")} named · {Count(explorer.Index.EdgeCount)} references indexed", 1);
    }

    private void RunAnalyzers(AnalyzerStage stage)
    {
        foreach (IFindingAnalyzer analyzer in _analyzers.Where(a => a.Stage == stage))
        {
            try
            {
                foreach (AnalyzerResult result in analyzer.Analyze(_context!))
                {
                    _results.Add(result with { Finding = result.Finding with { Id = UniqueId(result.Finding.Id, _results.Select(r => r.Finding.Id).ToHashSet()) } });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken analyzer must not sink the diagnosis; say so honestly instead.
                _results.Add(new AnalyzerResult(new Finding(
                    $"analyzer-failed.{analyzer.Name}", analyzer.Name, Severity.Info, Confidence.Low,
                    $"The {analyzer.Name} analyzer couldn't finish",
                    ex.Message,
                    "This dump has a shape the analyzer didn't expect, so its checks are missing from this diagnosis. Other findings are unaffected.",
                    ["Treat the absence of this analyzer's findings as unknown, not as healthy."],
                    [], [], 1)));
            }
        }
    }

    /// <summary>Pins, links and compare look findings up by id, so a repeat gets a number; the first keeps the plain id.</summary>
    public static string UniqueId(string id, IReadOnlySet<string> taken)
    {
        string unique = id;
        for (int n = 2; taken.Contains(unique); n++)
        {
            unique = $"{id}.{n}";
        }

        return unique;
    }

    private Task<Diagnosis> PublishAsync(bool complete) => PublishCoreAsync(complete);

    private async Task<Diagnosis> PublishCoreAsync(bool complete)
    {
        List<AnalyzerResult> ranked = _results.OrderByDescending(r => r.Finding.Score).ToList();
        DumpMetadata md = _index.Loaded.Metadata;
        RuntimeInfo? rt = md.PrimaryRuntime();
        DumpSummary summary = new(
            md.DumpPath,
            Path.GetFileName(md.DumpPath),
            md.FileSizeBytes,
            rt is null ? "unknown runtime" : $"{(rt.Family == Core.Dump.RuntimeFamily.NetFramework ? ".NET Fx" : ".NET")} {rt.ProductVersion}",
            md.Architecture.ToString().ToLowerInvariant(),
            _context?.Threads.Count ?? md.ThreadCount,
            md.ProcessName,
            DacLabel(rt?.DacTier));

        Verdict verdict;
        IReadOnlyList<Vital> vitals;
        IReadOnlyList<RequestCount> busiest;
        if (_context is not null && _overview is not null)
        {
            CaptureState capture = CaptureState.Build(_context, ranked);
            Capture = capture;
            verdict = VerdictSynthesizer.Synthesize(ranked, _context, complete, capture);
            vitals = VitalsBuilder.Build(_context, _overview, _pool);
            busiest = _context.Threads.Where(t => t.Request is not null)
                .GroupBy(t => t.Request!).Select(g => new RequestCount(g.Key, g.Count()))
                .OrderByDescending(r => r.Threads).ThenBy(r => r.Route).Take(6).ToList();
        }
        else
        {
            verdict = new Verdict(Severity.Ok, Confidence.Low, "Analyzing…", "Reading threads and locks.", [], null);
            vitals = [];
            busiest = [];
        }

        Diagnosis diagnosis = new(
            Diagnosis.CurrentSchemaVersion,
            summary,
            verdict,
            vitals,
            ranked.Select(r => r.Finding).ToList(),
            busiest,
            StageSnapshot(),
            _index.OpenSeconds + _clock.Elapsed.TotalSeconds,
            complete,
            FromCache: false,
            _time.GetUtcNow());

        await _publish(diagnosis).ConfigureAwait(false);
        return diagnosis;
    }

    /// <summary>What the process was doing at capture, as of the last snapshot published.</summary>
    public CaptureState? Capture { get; private set; }

    private List<AnalysisStage> StageSnapshot()
    {
        lock (_stages)
        {
            return _stageOrder.Select(id => _stages[id]).ToList();
        }
    }

    private void SetStage(string id, string label, StageStatus status, double? seconds = null, string? detail = null, double? fraction = null, Tone tone = Tone.Neutral)
    {
        lock (_stages)
        {
            if (!_stages.ContainsKey(id))
            {
                _stageOrder.Add(id);
            }

            _stages[id] = new AnalysisStage(id, label, status, seconds, detail, fraction, tone);
        }
    }

    private static string? DacLabel(Core.Dump.DacResolutionTier? tier) => tier switch
    {
        Core.Dump.DacResolutionTier.EmbeddedInDump => "embedded in dump",
        Core.Dump.DacResolutionTier.LocalMachine => "local machine",
        Core.Dump.DacResolutionTier.AppCache => "local cache",
        Core.Dump.DacResolutionTier.SymbolServer => "symbol server",
        _ => null,
    };
}

public static class AnalyzerCatalog
{
    public static IReadOnlyList<IFindingAnalyzer> All =>
    [
        new DeadlockAnalyzer(),
        new CrashCauseAnalyzer(),
        new ContentionAnalyzer(),
        new HotThreadAnalyzer(),
        new AsyncLockAnalyzer(),
        new ConnectionPoolAnalyzer(),
        new ThreadPoolStarvationAnalyzer(),
        new SyncOverAsyncAnalyzer(),
        new AsyncStacksAnalyzer(),
        new ExceptionsAnalyzer(),
        new FinalizerAnalyzer(),
        new HeapDominanceAnalyzer(),
        new LohFragmentationAnalyzer(),
        new HttpClientAnalyzer(),
        new TimerLeakAnalyzer(),
        new DuplicateStringsAnalyzer(),
        new EventHandlerLeakAnalyzer(),
        new GcHandleAnalyzer(),
        new ThreadCountAnalyzer(),
        new DynamicAssemblyAnalyzer(),
    ];
}
