using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Sync-over-async: threads blocked on <c>.Result</c>, <c>.Wait()</c> or
/// <c>GetAwaiter().GetResult()</c> of a task, from application code. Each one holds a pool
/// thread hostage while the async work it waits for may itself need a pool thread.
/// </summary>
public sealed class SyncOverAsyncAnalyzer : IFindingAnalyzer
{
    public string Name => "sync-over-async";

    public AnalyzerStage Stage => AnalyzerStage.Threads;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        // A console app's Main blocking on its own top-level task is normal; don't flag it.
        List<ThreadRecord> blocked = context.Threads.Where(t => t.Wait == WaitKind.Task && t.Role != ThreadRole.Main && t.WhereIsApp).ToList();
        foreach (IGrouping<string?, ThreadRecord> group in blocked.GroupBy(t => t.WhereName).OrderByDescending(g => g.Count()))
        {
            int n = group.Count();
            string where = group.Key ?? "?";
            string how = group.First().StateLabel;
            string? request = group.Select(t => t.Request).FirstOrDefault(r => r is not null);
            Severity severity = n >= 3 ? Severity.Warning : Severity.Info;
            List<EntityRef> evidence = new();
            if (request is not null)
            {
                evidence.Add(EntityUri.RequestRef(request, $"{n} threads"));
            }

            evidence.AddRange(group.Take(4).Select(AnalysisContext.ThreadRef));
            yield return new AnalyzerResult(new Finding(
                $"sync-over-async.{where}",
                Name,
                severity,
                Confidence.High,
                $"Sync-over-async: {Plural(n, "thread")} block on {Code(how)} in {Code(where)}",
                (request is null ? "" : $"Serving {Code(request)} · ") + $"each holds a thread-pool thread while it waits",
                "Each thread is parked waiting for an async operation to finish. That operation's continuation usually needs a pool thread too, so under load the waiting threads starve the pool, and with a synchronization context it can deadlock outright.",
                [
                    $"Make the call chain async end to end: {Code("await")} the task in {Code(where)} instead of {Code(how)}, and make its callers async too.",
                    "See what the awaited work is itself waiting for: Threads › Async stacks.",
                    "If it can't be async yet, at least bound how many requests can block like this at once.",
                ],
                [Symptom.Hang, Symptom.SlowCpu],
                evidence,
                Scores.For(severity, Confidence.High, Math.Min(1, n / 100.0))));
        }
    }
}
