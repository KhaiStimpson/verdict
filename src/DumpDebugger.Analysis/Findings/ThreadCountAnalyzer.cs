using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Too many dedicated threads: dozens or hundreds of non-pool threads parked at the same
/// application method, which is what a thread per connection, device or job looks like.
/// </summary>
public sealed class ThreadCountAnalyzer : IFindingAnalyzer
{
    private const int MinThreads = 50;
    private const int WarnThreads = 100;

    public string Name => "thread-count";

    public AnalyzerStage Stage => AnalyzerStage.Threads;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        List<ThreadRecord> dedicated = context.Threads.Where(t => t.Role == ThreadRole.Background && t.WhereIsApp).ToList();
        foreach (IGrouping<string, ThreadRecord> group in dedicated.GroupBy(t => t.WhereName ?? t.Where ?? "?").Where(g => g.Count() >= MinThreads).OrderByDescending(g => g.Count()).Take(2))
        {
            int n = group.Count();
            string where = group.Key;
            string state = group.GroupBy(t => t.StateLabel).OrderByDescending(g => g.Count()).First().Key;
            int parked = group.Count(t => t.State is ThreadState.Blocked or ThreadState.Waiting);
            Severity severity = n >= WarnThreads ? Severity.Warning : Severity.Info;
            yield return new AnalyzerResult(new Finding(
                $"threads.dedicated.{where}", Name, severity, Confidence.High,
                $"{Plural(n, "dedicated thread")} are in {Code(where)}" + (parked >= n * 0.75 ? $", almost all waiting ({state})" : ""),
                $"{Plural(context.Threads.Count, "thread")} in the process · {n} started by the app for the same job",
                "Every thread reserves its own stack (1 MB by default) and has to be scheduled by the operating system, whether it's working or waiting. Hundreds of threads parked at the same line usually mean a thread per connection, device or job: it works at small scale, then memory and context switching climb with every one added.",
                [
                    $"Make the wait in {Code(where)} asynchronous (`await channel.Reader.ReadAsync()`, `await semaphore.WaitAsync()`, async I/O), so waiting doesn't hold a thread.",
                    "If the work is CPU-bound, use a small fixed set of workers reading from a shared queue (`Channel<T>`, `Parallel.ForEachAsync`) instead of a thread per item.",
                    "Open one of the threads and read the bottom of its stack to find where they are started.",
                ],
                [Symptom.SlowCpu, Symptom.HighMemory],
                group.Take(4).Select(AnalysisContext.ThreadRef).ToList(),
                Scores.For(severity, Confidence.High, Math.Min(1, n / 500.0))));
        }
    }
}
