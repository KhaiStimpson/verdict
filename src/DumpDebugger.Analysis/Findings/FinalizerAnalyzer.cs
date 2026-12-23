using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Locks;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Finalizer backlog: objects queued for finalization (f-reachable) pile up, usually because
/// the single finalizer thread is blocked inside a finalizer.
/// </summary>
public sealed class FinalizerAnalyzer : IFindingAnalyzer
{
    public string Name => "finalizer";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        Dictionary<string, int> queue = new();
        int total = 0;
        foreach (ClrRoot root in context.Runtime.Heap.EnumerateFinalizerRoots())
        {
            string name = root.Object.Type?.Name ?? "?";
            queue[name] = queue.GetValueOrDefault(name) + 1;
            total++;
        }

        ThreadRecord? finalizer = context.Threads.FirstOrDefault(t => t.Role == ThreadRole.Finalizer);
        bool blocked = finalizer is { State: ThreadState.Blocked or ThreadState.Waiting } && finalizer.WhereIsApp;
        if (!(blocked && total > 0) && total < 10_000)
        {
            yield break;
        }

        KeyValuePair<string, int> top = queue.OrderByDescending(kv => kv.Value).First();
        EntityRef? lockRef = finalizer?.WaitingOnLock is { } l && context.Locks.Locks.TryGetValue(l, out LockRecord? lk) ? lk.Ref : null;
        string why = blocked
            ? $"Finalizer thread stuck in {Code(finalizer!.WhereName ?? "?")}" + (lockRef is not null ? $" waiting for {Chip(lockRef.Uri)}" + (finalizer.WaitingOnThread is { } o ? $" held by {Chip(EntityUri.Thread(o))}" : "") : $" ({finalizer.StateLabel.ToLowerInvariant()})")
            : "The finalizer thread is running but can't keep up";
        List<EntityRef> evidence = new();
        if (finalizer is not null)
        {
            evidence.Add(AnalysisContext.ThreadRef(finalizer));
        }

        if (lockRef is not null)
        {
            evidence.Add(lockRef);
        }

        if (finalizer?.WaitingOnThread is { } owner && context.ThreadsById.TryGetValue(owner, out ThreadRecord? ot))
        {
            evidence.Add(AnalysisContext.ThreadRef(ot));
        }

        evidence.Add(EntityUri.TypeRef(top.Key, FrameClassifier.ShortTypeName(top.Key), $"{Count(top.Value)} waiting"));
        Severity severity = blocked ? Severity.Critical : Severity.Warning;
        yield return new AnalyzerResult(new Finding(
            "finalizer.backlog", Name, severity, Confidence.High,
            blocked
                ? $"Finalizer thread is blocked; {Count(total)} objects are waiting to be finalized"
                : $"{Count(total)} objects are waiting to be finalized",
            why + $" · mostly {Code(FrameClassifier.ShortTypeName(top.Key))} ({Count(top.Value)})",
            "One thread runs every finalizer, one at a time. While it's stuck, nothing that needs finalizing is released, so memory and any native handles those objects own keep growing until the process runs out.",
            [
                blocked ? $"Never block in a finalizer: remove the lock or I/O from {Code(finalizer!.WhereName ?? "the finalizer")}; wrap native resources in a {Code("SafeHandle")} instead." : "Make finalizers trivial and fast, or remove them.",
                $"Dispose {Code(FrameClassifier.ShortTypeName(top.Key))} deterministically ({Code("using")}) and call {Code("GC.SuppressFinalize")}, so the finalizer has nothing to do.",
                finalizer?.WaitingOnThread is { } holder ? $"See why {Chip(EntityUri.Thread(holder))} holds the lock and never releases it." : "Check what the finalizer thread's stack is doing.",
            ],
            [Symptom.HighMemory, Symptom.Hang],
            evidence,
            Scores.For(severity, Confidence.High, Math.Min(1, total / 50_000.0)),
            FindingVisual.WaitGraph));
    }
}
