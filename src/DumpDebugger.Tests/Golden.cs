using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DumpDebugger.Analysis;
using DumpDebugger.Analysis.Findings;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Tests;

/// <summary>
/// Golden snapshots of what an analyzer says about a DumpGen scenario. Thread ids and addresses
/// change from capture to capture, so they're normalized away; everything a user reads
/// (titles, verdict, next steps, groupings) is compared exactly. Set UPDATE_GOLDEN=1 to accept
/// a deliberate change or write a new golden file.
/// </summary>
internal static partial class Golden
{
    public static void Assert(string name, string actual)
    {
        string path = Repo.Path("src", "DumpDebugger.Tests", "Golden", name + ".txt");
        actual = actual.Replace("\r\n", "\n");
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }

        Xunit.Assert.True(File.Exists(path), $"Golden '{name}' is missing. Run with UPDATE_GOLDEN=1 to write it, then review and commit it.");
        string expected = File.ReadAllText(path).Replace("\r\n", "\n");
        Xunit.Assert.True(expected == actual, $"Golden '{name}' differs. Re-run with UPDATE_GOLDEN=1 if the change is intended.\n--- expected\n{expected}\n--- actual\n{actual}");
    }

    public static async Task<(Diagnosis Diagnosis, ThreadGroupsResult Groups)> AnalyzeAsync(string scenario)
    {
        string dump = await FixtureDumps.GetAsync(scenario);
        using DumpIndex index = await DumpIndex.OpenAsync(dump);
        AnalysisPipeline pipeline = new(index, _ => Task.CompletedTask);
        Diagnosis diagnosis = await pipeline.RunAsync(includeHeap: true, CancellationToken.None);
        if (pipeline.Capture is { } capture)
        {
            Captures.AddOrUpdate(diagnosis, capture);
        }

        (IReadOnlyList<ThreadRecord> threads, _) = await index.EnsureThreadsAsync(CancellationToken.None);
        ThreadGroupsResult groups = ThreadQueries.Groups(threads, new ThreadGroupsQuery(ThreadGrouping.Stack, ThreadStateFilter.All, null));
        return (diagnosis, groups);
    }

    /// <summary>The user-visible content of a diagnosis, normalized for comparison.</summary>
    public static string Render(Diagnosis d, ThreadGroupsResult? groups = null, Func<Finding, bool>? include = null)
    {
        Dictionary<string, string> labels = d.Verdict.Entities.Concat(d.Findings.SelectMany(f => f.Evidence))
            .GroupBy(e => e.Uri).ToDictionary(g => g.Key, g => g.First().Label);
        string text = RenderCore(d, groups, include);
        text = Chip().Replace(text, m => labels.TryGetValue(m.Groups[1].Value, out string? label) ? $"[{label}]" : m.Value);
        return Normalize(text);
    }

    /// <summary>The capture state each analyzed diagnosis was judged with (it isn't part of the contract yet).</summary>
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Diagnosis, CaptureState> Captures = new();

    private static string RenderCore(Diagnosis d, ThreadGroupsResult? groups, Func<Finding, bool>? include)
    {
        StringBuilder sb = new();
        sb.AppendLine(CultureInfo.InvariantCulture, $"verdict: {d.Verdict.Severity}/{d.Verdict.Confidence}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  {d.Verdict.Headline}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  {d.Verdict.Body}");
        if (Captures.TryGetValue(d, out CaptureState? c))
        {
            // Only what a capture decides: exact counts depend on timing and the pool's size on the core count.
            string inFlight = c.RequestsInFlight is null ? "unknown" : Math.Max(c.RequestsOnThreads, c.RequestsInFlight.Value) > 0 ? "some" : "none";
            sb.AppendLine(CultureInfo.InvariantCulture, $"capture: {c.Activity}/{c.Confidence} server={c.IsServer} requests={inFlight} pool-busy={c.PoolBusy}");
        }

        foreach (Finding f in d.Findings.Where(include ?? (_ => true)))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"finding {f.Id} {f.Severity}/{f.Confidence} [{string.Join(",", f.Symptoms)}]");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  title: {f.Title}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  why: {f.Why}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  means: {f.WhatItMeans}");
            foreach (string step in f.NextSteps)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  next: {step}");
            }

            foreach (EntityRef e in f.Evidence.OrderBy(e => e.Kind).ThenBy(e => e.Label, StringComparer.Ordinal))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  evidence: {e.Kind} {e.Label}");
            }
        }

        if (groups is not null)
        {
            foreach (string line in groups.Groups.Where(g => g.WhereIsApp)
                         .Select(g => $"group: {g.Count} × {g.Where} | {g.Request} | {g.StateLabel}{(g.InDeadlock ? " (deadlock)" : "")}")
                         .Select(Normalize)
                         .OrderBy(l => l, StringComparer.Ordinal))
            {
                sb.AppendLine(line);
            }
        }

        return sb.ToString();
    }

    public static string Normalize(string s)
    {
        s = Address().Replace(s, "0x…");
        s = ThreadUri().Replace(s, "thread/N");
        s = ThreadNumber().Replace(s, "#N");
        s = WorkItems().Replace(s, "N work items");
        s = CpuTime().Replace(s, "N of CPU used$1");
        s = RepeatedValues().Replace(s, "N distinct values repeated");
        s = PoolWorkers().Replace(s, "of N pool workers");
        s = LiveSockets().Replace(s, "N live sockets");
        s = ThreadTotal().Replace(s, "N threads (");
        return s;
    }

    /// <summary>
    /// hotcpu starts four import threads, but one can be between two regex steps at the instant of
    /// the capture and not count as running there. How many were caught is not what the golden is about.
    /// </summary>
    public static string AnyNumberOfImportThreads(string s)
    {
        s = RegexThreads().Replace(s, "N threads are");
        s = ImportGroup().Replace(s, "group: N × SkuValidator");
        return RepeatedThreadEvidence().Replace(s, "  evidence: Thread #N, repeated$1");
    }

    [GeneratedRegex(@"\b\d+ threads are(?= (?:stuck at full|burning) CPU in a regular expression)")]
    private static partial Regex RegexThreads();

    [GeneratedRegex(@"group: \d+ × SkuValidator")]
    private static partial Regex ImportGroup();

    [GeneratedRegex(@"(?:  evidence: Thread #N(\r?\n)){2,}")]
    private static partial Regex RepeatedThreadEvidence();

    [GeneratedRegex(@"{{([^}]+)}}")]
    private static partial Regex Chip();

    [GeneratedRegex(@"\d[\d,]* work items?")]
    private static partial Regex WorkItems();

    // CPU time depends on how long the capture took: "6.1 s of CPU used (98% of its lifetime)".
    [GeneratedRegex(@"[\d.,]+ (?:s|min|h) of CPU used( between them)?(?: \(\d+% of (?:its lifetime|their lifetimes)\))?")]
    private static partial Regex CpuTime();

    // Counts every duplicated string on the heap, including the runtime's own, which vary by machine (125 here, 128 on CI).
    [GeneratedRegex(@"\d[\d,]* distinct values repeated")]
    private static partial Regex RepeatedValues();

    /// <summary>The pool's size follows the machine's core count.</summary>
    [GeneratedRegex(@"of \d+ pool workers")]
    private static partial Regex PoolWorkers();

    /// <summary>How many sockets are open at capture depends on how far the scenario's connections got.</summary>
    [GeneratedRegex(@"\d[\d,]* live sockets")]
    private static partial Regex LiveSockets();

    /// <summary>The runtime starts a background thread or two depending on the machine.</summary>
    [GeneratedRegex(@"\b\d+ threads? \(")]
    private static partial Regex ThreadTotal();

    [GeneratedRegex("0x[0-9a-f]{6,}")]
    private static partial Regex Address();

    [GeneratedRegex(@"thread/\d+")]
    private static partial Regex ThreadUri();

    [GeneratedRegex(@"#\d+")]
    private static partial Regex ThreadNumber();
}
