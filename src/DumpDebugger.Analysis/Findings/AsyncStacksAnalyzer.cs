using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>Many async operations suspended at the same application method, waiting on the same thing.</summary>
public sealed class AsyncStacksAnalyzer : IFindingAnalyzer
{
    private const int MinCount = 20;

    public string Name => "async-stacks";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        IReadOnlyList<AsyncStackGroup> groups = context.AsyncStacks?.Groups ?? [];
        foreach (AsyncStackGroup g in groups.Where(g => g.FirstAppFrame is not null && g.Count >= MinCount).Take(3))
        {
            yield return new AnalyzerResult(new Finding(
                $"async.suspended.{g.FirstAppFrame}",
                Name,
                Severity.Info,
                Confidence.Medium,
                $"{Plural(g.Count, "async operation")} are suspended in {Code(g.FirstAppFrame!)}, awaiting {g.Awaiting}",
                $"Logical stack: {string.Join(" ← ", g.Frames.Take(4).Select(Code))}{(g.Frames.Count > 4 ? " ← …" : "")}",
                "These operations aren't on any thread: they're awaiting something and will resume when it completes. Many of them stopped at the same place means whatever they await is slow or never finishes.",
                [
                    $"Find out why {g.Awaiting} doesn't complete: a downstream that doesn't answer, a missing timeout, or a TaskCompletionSource nobody sets.",
                    "Give outbound calls a timeout or CancellationToken so they fail fast instead of piling up.",
                ],
                [Symptom.Hang, Symptom.SlowCpu],
                g.Samples.Take(1).Select(a => EntityUri.ObjectRef(a, g.Frames[0], "innermost async state machine")).ToList(),
                Scores.For(Severity.Info, Confidence.Medium, Math.Min(1, g.Count / 200.0))));
        }
    }
}
