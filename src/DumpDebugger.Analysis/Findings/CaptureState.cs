using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

public enum CaptureActivity
{
    /// <summary>Not enough read yet to say (the heap hasn't been walked).</summary>
    Unknown,

    /// <summary>Nothing in flight: no requests, outbound calls, busy workers or queued work.</summary>
    Idle,

    /// <summary>Work in flight and nothing stuck.</summary>
    Busy,

    /// <summary>Work is stuck: a deadlock, starvation, an exhausted pool, or callers queued behind something.</summary>
    Stalled,

    /// <summary>Threads were burning CPU in application code.</summary>
    CpuBound,

    /// <summary>The dump was written as the process went down.</summary>
    Crashing,
}

/// <summary>
/// What the process was doing when the dump was taken. A dump is one moment: if nothing was in
/// flight, it can't explain a slowdown or a timeout that happens at other times, and the verdict
/// has to say so instead of promoting whatever static oddity ranks first.
/// </summary>
public sealed record CaptureState(
    CaptureActivity Activity,
    Confidence Confidence,
    int RequestsOnThreads,
    int? RequestsInFlight,
    int? OutboundHttp,
    int PoolBusy,
    int PoolTotal,
    int? Queued,
    bool IsServer,
    int Abandoned = 0)
{
    /// <summary>"0 requests in flight · 0 of 5 pool workers busy · nothing queued".</summary>
    public string Summary
    {
        get
        {
            List<string> parts = new();
            int requests = Math.Max(RequestsOnThreads, RequestsInFlight ?? 0);
            if (RequestsInFlight is { } heap && heap > RequestsOnThreads)
            {
                parts.Add($"{Plural(requests, "request")} in flight ({RequestsOnThreads} on threads, {heap - RequestsOnThreads} awaiting I/O"
                          + (Abandoned > 0 ? $", {Abandoned} of them unreachable and unable to finish)" : ")"));
            }
            else if (IsServer || requests > 0)
            {
                parts.Add($"{Plural(requests, "request")} in flight");
            }

            if (OutboundHttp is > 0)
            {
                parts.Add($"{Plural(OutboundHttp.Value, "outbound HTTP call")} waiting for a response");
            }

            if (PoolTotal > 0)
            {
                parts.Add($"{PoolBusy} of {PoolTotal} pool workers busy");
            }

            if (Queued is { } q)
            {
                parts.Add(q == 0 ? "nothing queued" : $"{Count(q)} work items queued");
            }

            return string.Join(", ", parts);
        }
    }

    public static CaptureState Build(AnalysisContext context, IReadOnlyList<AnalyzerResult> results)
    {
        IReadOnlyList<ThreadRecord> threads = context.Threads;
        int onThreads = threads.Count(t => t.Request is not null);
        List<ThreadRecord> workers = threads.Where(t => t.Role is ThreadRole.PoolWorker or ThreadRole.Request).ToList();
        int busy = workers.Count(t => t.State != ThreadState.Idle);
        InFlightCensus? census = context.InFlight;
        int? queued = context.Pool?.QueuedWorkItems;
        bool isServer = census?.IsServer == true || onThreads > 0;

        CaptureActivity activity;
        Confidence confidence = Confidence.High;
        if (context.Metadata.IsCrashDump || results.Any(r => r.Finding.Symptoms.Contains(Symptom.Crash) && r.Finding.Severity == Severity.Critical))
        {
            activity = CaptureActivity.Crashing;
        }
        else if (results.Any(r => r.Finding.Severity == Severity.Critical && r.Finding.Symptoms.Contains(Symptom.Hang)))
        {
            activity = CaptureActivity.Stalled;
        }
        else if (results.Any(r => r.Finding.Analyzer == "hot-threads" && r.Finding.Severity >= Severity.Warning))
        {
            activity = CaptureActivity.CpuBound;
            confidence = Confidence.Medium;
        }
        else if (onThreads + (census?.Requests ?? 0) + (census?.OutboundHttp ?? 0) + busy > 0 || queued > 0)
        {
            activity = CaptureActivity.Busy;
        }
        else if (census is null)
        {
            // Threads only: async work suspended on I/O isn't visible yet.
            activity = CaptureActivity.Unknown;
            confidence = Confidence.Low;
        }
        else
        {
            activity = CaptureActivity.Idle;
            confidence = census.Requests is null || queued is null ? Confidence.Medium : Confidence.High;
        }

        return new CaptureState(activity, confidence, onThreads, census?.Requests, census?.OutboundHttp, busy, workers.Count, queued, isServer, census?.Abandoned ?? 0);
    }
}
