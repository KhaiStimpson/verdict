using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Exceptions: the crash itself (from the minidump's exception stream), exceptions in flight on
/// threads (thrown and still being handled, e.g. stuck in a catch block), and exception storms
/// (thousands of exception objects alive, usually kept by a log or list).
/// </summary>
public sealed class ExceptionsAnalyzer : IFindingAnalyzer
{
    // The runtime preallocates one of each of these at startup; they're not the app's.
    private static readonly HashSet<string> Preallocated = ["System.OutOfMemoryException", "System.StackOverflowException", "System.ExecutionEngineException", "System.Threading.ThreadAbortException"];

    private static readonly HashSet<string> FatalMarkers = ["System.StackOverflowException", "System.ExecutionEngineException"];

    public string Name => "exceptions";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        // A minidump exception stream names the crashing thread exactly. Dumps written by the
        // runtime's own crash dumper (createdump) don't carry one; there the crashing thread is
        // the one caught mid-dispatch with no handler run yet, which is strong but not proof.
        int? crashOs = context.Metadata.CrashThreadOsId;
        ThreadRecord? crashThread = crashOs is { } os ? context.Threads.FirstOrDefault(t => t.OsId == os) : null;
        Confidence confidence = Confidence.High;
        if (crashThread is null && context.Threads.Count(t => t.ExceptionDispatching) == 1)
        {
            crashThread = context.Threads.Single(t => t.ExceptionDispatching);
            confidence = Confidence.Medium;
        }

        if (crashThread?.Exception is { } crashType && !FatalMarkers.Contains(crashType))
        {
            string? msg = crashThread.ExceptionMessage;
            string crashed = confidence == Confidence.High ? "The process crashed" : "The process was crashing";
            yield return new AnalyzerResult(new Finding(
                "exceptions.crash", Name, Severity.Critical, confidence,
                $"{crashed}: unhandled {Code(FrameClassifier.ShortTypeName(crashType))}" + (crashThread.ExceptionThrownIn is { } at ? $" in {Code(at)}" : ""),
                msg is null ? $"On thread #{crashThread.Id}" : $"\"{Clip(msg, 140)}\" · thread #{crashThread.Id}",
                "An exception reached the top of a thread without being caught, so the runtime terminated the process. This dump was written as it went down; the thread below is where it happened.",
                [
                    $"Open {Chip(EntityUri.Thread(crashThread.Id))} and read the stack: the exception was thrown at the first application frame.",
                    "Handle the failure where it's thrown, or catch it at the thread's entry point (background threads and fire-and-forget tasks need their own try/catch).",
                ],
                [Symptom.Crash],
                [AnalysisContext.ThreadRef(crashThread)],
                Scores.For(Severity.Critical, confidence, 1)),
                VerdictHeadline: $"{crashed} with an unhandled {FrameClassifier.ShortTypeName(crashType)}" + (crashThread.ExceptionThrownIn is { } where ? $" thrown in {where}." : "."),
                VerdictBody: msg is null ? $"It was thrown on {Chip(EntityUri.Thread(crashThread.Id))}." : $"\"{Clip(msg, 200)}\" on {Chip(EntityUri.Thread(crashThread.Id))}.");
        }

        // StackOverflowException and ExecutionEngineException on a thread are the runtime's own
        // markers for a fatal error (a stack overflow, a FailFast): the crash analyzer explains those.
        foreach (IGrouping<(string? Exception, string? WhereName), ThreadRecord> group in context.Threads.Where(t => t.Exception is not null && t != crashThread && !FatalMarkers.Contains(t.Exception))
                     .GroupBy(t => (t.Exception, t.WhereName)).OrderByDescending(g => g.Count()))
        {
            int n = group.Count();
            ThreadRecord first = group.First();
            bool stuck = group.All(t => t.State is ThreadState.Blocked or ThreadState.Waiting);
            Severity severity = stuck && n >= 3 ? Severity.Warning : Severity.Info;
            List<string> steps = new();
            if (stuck)
            {
                steps.Add($"These threads are waiting inside the handler ({Code(first.WhereName ?? "?")}): bound the retry or back-off (attempts and total time) and fail the request instead of waiting forever.");
            }

            if (first.ExceptionThrownIn is { } thrower)
            {
                steps.Add($"Fix the cause: {Code(FrameClassifier.ShortTypeName(first.Exception))} is thrown in {Code(thrower)}.");
            }

            steps.Add("Open a thread to see the full stack and the exception's message.");
            yield return new AnalyzerResult(new Finding(
                $"exceptions.inflight.{first.Exception}.{first.WhereName}", Name, severity, Confidence.High,
                $"{Code(FrameClassifier.ShortTypeName(first.Exception))} in flight on {Plural(n, "thread")}" + (first.WhereName is { } w ? $", in {Code(w)}" : ""),
                (first.ExceptionMessage is { } m ? $"\"{Clip(m, 120)}\"" : "No message") + (stuck ? $" · {first.StateLabel.ToLowerInvariant()}" : ""),
                stuck
                    ? "Each of these threads caught an exception and is now waiting inside the handling code. Whatever it's waiting for keeps the request open; retry or back-off logic that never gives up looks exactly like this."
                    : "These threads are in the middle of handling an exception. That's normal on its own; it matters if the same exception keeps recurring or the handler is slow.",
                steps,
                [Symptom.Crash, Symptom.Hang],
                group.Take(5).Select(AnalysisContext.ThreadRef).ToList(),
                Scores.For(severity, Confidence.High, Math.Min(1, n / 20.0))));
        }

        // Exception storm: many exception objects alive on the heap.
        HeapModel? heap = context.Heap;
        if (heap is null || context.Explorer is null)
        {
            yield break;
        }

        List<TypeAggregate> exceptionTypes = heap.Types.Where(t => !Preallocated.Contains(t.Name) && IsExceptionType(context.Runtime, t)).ToList();
        // Exceptions that were thrown, caught and dropped are garbage until the next gen 2 GC:
        // only the ones something still references are a storm worth reporting.
        long total = exceptionTypes.Sum(t => t.Live);
        if (total < 500)
        {
            yield break;
        }

        TypeAggregate top = exceptionTypes.OrderByDescending(t => t.Live).First();
        int sample = SampleOf(context.Explorer.Index, top.Name, liveOnly: true);
        string? message = null;
        string? holder = null;
        if (sample >= 0)
        {
            ClrObject obj = context.Runtime.Heap.GetObject(context.Explorer.Index.Addresses[sample]);
            message = obj.ReadStringField("_message");
            holder = context.Explorer.FindRoots(new RootsQuery(obj.Address, RootPathMode.Shortest), CancellationToken.None).Paths.FirstOrDefault()?.Root.Label;
        }

        yield return new AnalyzerResult(new Finding(
            "exceptions.storm", Name, Severity.Info, Confidence.High,
            $"{Count(total)} exception objects are alive, mostly {Code(FrameClassifier.ShortTypeName(top.Name))}" + (holder is null ? "" : $" kept by {Code(holder.Replace("static ", ""))}"),
            (message is null ? "" : $"e.g. \"{Clip(message, 100)}\" · ") + $"{Count(top.Live)} × {FrameClassifier.ShortTypeName(top.Name)}",
            "Exceptions are expensive to throw (stack capture) and, kept in a list or log, they keep their stack traces and everything they reference alive. Thousands of them usually mean an exception used for control flow, or an error log with no cap.",
            [
                holder is null ? "Find what keeps them alive: open one and check its path to a GC root." : $"Cap or flush {Code(holder.Replace("static ", ""))}: keep the last N, or log and drop the object.",
                "If the same exception is thrown on a hot path, check the condition up front instead of throwing.",
            ],
            [Symptom.HighMemory, Symptom.SlowCpu],
            [EntityUri.TypeRef(top.Name, FrameClassifier.ShortTypeName(top.Name), $"{Count(top.Live)} instances")],
            Scores.For(Severity.Info, Confidence.High, Math.Min(1, total / 10_000.0))));
    }

    private static bool IsExceptionType(ClrRuntime runtime, TypeAggregate t) =>
        runtime.Heap.GetTypeByMethodTable(t.MethodTable)?.IsException == true;

    internal static int SampleOf(HeapIndex index, string typeName, bool liveOnly = false)
    {
        for (int i = 0; i < index.Count; i++)
        {
            if (index.TypeOf(i).Name == typeName && (!liveOnly || index.IsLive(i)))
            {
                return i;
            }
        }

        return -1;
    }

    private static string Clip(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
}
