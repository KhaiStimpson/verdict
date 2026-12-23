using DumpDebugger.Core.Contracts;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Picks the headline from the ranked findings and phrases it from templates, never free-form.
/// The top finding's own verdict phrasing wins when it has one (a deadlock knows how to say
/// "the app is hung"); otherwise its title and meaning are used; with nothing at warning or
/// above, the verdict says so plainly instead of inventing a problem.
/// <para>
/// What the process was doing at capture comes first. A dump is one moment: when a server was
/// idle, nothing in it can explain a timeout or a slowdown that happens at other times, so the
/// verdict says that and offers the top finding only as something worth a look. It doesn't
/// promote a static oddity to "the problem".
/// </para>
/// </summary>
public static class VerdictSynthesizer
{
    private const string CaptureAdvice =
        "A dump shows a single moment, so this one can't show what makes requests slow or fail at other times. Capture one while the problem is happening (for example `dotnet-dump collect -p <pid>`, or procdump with a CPU or performance-counter trigger), ideally two a few seconds apart.";

    public static Verdict Synthesize(IReadOnlyList<AnalyzerResult> ranked, AnalysisContext context, bool complete, CaptureState? capture = null)
    {
        AnalyzerResult? top = ranked.FirstOrDefault();
        bool idleServer = complete && capture is { Activity: CaptureActivity.Idle, IsServer: true };
        if (idleServer && (top is null || LeadsWithIdle(top.Finding)))
        {
            return Idle(top, capture!);
        }

        if (top is null || top.Finding.Severity < Severity.Warning)
        {
            int blocked = context.Threads.Count(t => t.State == ThreadState.Blocked);
            long? heap = context.Heap?.Overview.TotalBytes;
            long? live = context.Heap?.LiveBytes;
            string tail = complete
                ? "Nothing crossed a warning threshold. The views on the left have the detail if you're chasing something specific."
                : "Deeper analyzers are still running; this may change.";
            string okHeadline = !complete
                ? "Nothing alarming so far."
                : top is not null
                    ? $"No hang or deadlock found. Worth a look: {StripMarks(top.Finding.Title)}."
                    : "No hang, deadlock or memory problem stood out.";
            return new Verdict(
                Severity.Ok,
                complete ? Confidence.Medium : Confidence.Low,
                okHeadline,
                $"{Plural(context.Threads.Count, "thread")} ({blocked} blocked)"
                + (heap is { } h ? $" and a {Bytes(h)} managed heap" + (live is { } l && l < h * 0.8 ? $" ({Bytes(l)} of it still referenced; the rest is garbage the GC hadn't collected yet). " : ". ") : ". ")
                + tail,
                [],
                top?.Finding.Id);
        }

        Finding f = top.Finding;
        string headline = top.VerdictHeadline ?? Sentence(StripMarks(f.Title)) + ".";
        string body = top.VerdictBody ?? f.WhatItMeans;
        if (idleServer)
        {
            // A finding that holds whenever the dump was taken (a crash, a memory problem) still
            // leads, but the reader should know the dump can't speak to slowness.
            body += $" The process was otherwise idle at capture ({capture!.Summary}), so this dump can't show the cause of slow requests or timeouts.";
        }

        return new Verdict(f.Severity, f.Confidence, headline, body, f.Evidence, f.Id);
    }

    /// <summary>
    /// Whether an idle capture should lead the verdict instead of <paramref name="top"/>: everything
    /// except a critical finding (a crash, a deadlock) and findings about memory, which a dump
    /// shows correctly whenever it is taken.
    /// </summary>
    private static bool LeadsWithIdle(Finding top) =>
        top.Severity < Severity.Critical && !(top.Symptoms.Count > 0 && top.Symptoms.All(s => s == Symptom.HighMemory));

    private static Verdict Idle(AnalyzerResult? top, CaptureState capture)
    {
        string worth = top is null ? "" : $" Still worth a look, whatever the load: {StripMarks(top.Finding.Title)}.";
        return new Verdict(
            top is { Finding.Severity: >= Severity.Warning } ? Severity.Info : Severity.Ok,
            capture.Confidence,
            "The process was idle when this dump was taken.",
            $"{Sentence(capture.Summary)}. {CaptureAdvice}{worth}",
            top?.Finding.Evidence ?? [],
            top?.Finding.Id);
    }

    /// <summary>Headlines are plain sentences: drop the code marks from a title.</summary>
    private static string StripMarks(string s) => s.Replace("`", "");
}
