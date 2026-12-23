using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Thread-pool starvation: every pool worker is busy (and almost all of them waiting, not
/// working) while work items queue up. Requests that have nothing to do with the stuck code
/// stall too, because they can't get a thread.
/// </summary>
public sealed class ThreadPoolStarvationAnalyzer : IFindingAnalyzer
{
    public string Name => "threadpool-starvation";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        List<ThreadRecord> workers = context.Threads.Where(t => t.Role is ThreadRole.PoolWorker or ThreadRole.Request).ToList();
        if (workers.Count < 4)
        {
            yield break;
        }

        List<ThreadRecord> busy = workers.Where(t => t.State != ThreadState.Idle).ToList();
        int waiting = busy.Count(t => t.State is ThreadState.Blocked or ThreadState.Waiting);
        int queued = context.Pool?.QueuedWorkItems ?? 0;
        int? max = context.Pool?.MaxThreads;
        bool atMax = max is { } m && workers.Count >= m;
        if (busy.Count < workers.Count || waiting < busy.Count * 0.75 || (queued == 0 && !atMax))
        {
            yield break;
        }

        // Where are they stuck? The biggest group of busy workers, by app frame and wait.
        IGrouping<(string?, string StateLabel), ThreadRecord> top = busy.GroupBy(t => (t.WhereName ?? t.Where, t.StateLabel)).OrderByDescending(g => g.Count()).First();
        string? topRequest = top.Select(t => t.Request).FirstOrDefault(r => r is not null);
        Severity severity = queued >= 100 || top.Any(t => t.InDeadlock) ? Severity.Critical : Severity.Warning;

        string title = $"Thread pool starved: all {workers.Count} workers busy" + (queued > 0 ? $", {Plural(queued, "work item")} queued" : "");
        string why = $"{top.Count()} blocked in {Code(top.Key.Item1 ?? "?")} ({top.Key.StateLabel})"
                  + (atMax ? $" · pool at its maximum of {max}" : "");
        string meaning = "Every thread-pool thread is stuck waiting, so new work (including requests that have nothing to do with the stuck code) can't start until one frees up. "
                      + (atMax
                          ? $"The pool is also at its configured maximum ({max}), so it can't add threads at all."
                          : "The pool adds threads only gradually once it notices, which is why the app feels hung rather than slow.");

        List<string> steps = new()
        {
            $"Find what the workers wait on: {Code(top.Key.Item1 ?? "?")} is waiting on {Code(top.Key.StateLabel)}" + (topRequest is null ? "." : $" while serving {Chip(EntityUri.Request(topRequest))}."),
            "Don't block pool threads: make the waiting call async (`await` the I/O, `await semaphore.WaitAsync()`), so the thread returns to the pool while it waits.",
            atMax
                ? $"Check why the pool is capped at {max} (`ThreadPool.SetMaxThreads` or `System.Threading.ThreadPool.MaxThreads` in runtimeconfig)."
                : "As a stopgap, `ThreadPool.SetMinThreads` lets the pool start with more threads. It treats the symptom, not the cause.",
        };

        List<EntityRef> evidence = new();
        if (topRequest is not null)
        {
            evidence.Add(EntityUri.RequestRef(topRequest, $"{top.Count()} threads"));
        }

        evidence.AddRange(top.Take(4).Select(AnalysisContext.ThreadRef));
        yield return new AnalyzerResult(new Finding(
            $"threadpool.starved", Name, severity, Confidence.High, title, why, meaning, steps,
            [Symptom.Hang, Symptom.SlowCpu], evidence,
            Scores.For(severity, Confidence.High, Math.Min(1, (queued + workers.Count) / 300.0))),
            VerdictHeadline: $"The app is unresponsive: all {workers.Count} thread-pool workers are blocked" + (queued > 0 ? $" and {Plural(queued, "work item")} {(queued == 1 ? "is" : "are")} waiting for a thread." : "."),
            VerdictBody: $"{top.Count()} of them are waiting in {Code(top.Key.Item1 ?? "?")} ({top.Key.StateLabel}). Until they're released, nothing else that needs a pool thread can run.");
    }
}
