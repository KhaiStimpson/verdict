using System.Globalization;
using System.Text.RegularExpressions;
using DumpDebugger.Analysis.Findings;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Tests;

/// <summary>
/// R5: every analyzer has a DumpGen scenario and a golden snapshot. Each golden covers the
/// verdict plus the findings that scenario is about; other findings (e.g. async counts that
/// depend on how far background I/O got) are asserted loosely, not snapshotted.
/// </summary>
public class AnalyzerPackTests
{
    public static TheoryData<string, string, Severity> Scenarios => new()
    {
        { "threadpool", "threadpool-starvation", Severity.Critical },
        { "syncoverasync", "sync-over-async", Severity.Warning },
        { "exceptions", "exceptions", Severity.Warning },
        { "finalizer", "finalizer", Severity.Critical },
        { "loh", "loh-fragmentation", Severity.Warning },
        { "httpclient", "http-sockets", Severity.Warning },
        { "timers", "timers", Severity.Warning },
        { "crash", "exceptions", Severity.Critical },
        { "strings", "duplicate-strings", Severity.Warning },
        { "events", "event-handlers", Severity.Warning },
        { "pinned", "gc-handles", Severity.Warning },
        { "threads", "thread-count", Severity.Warning },
        { "asynclock", "async-locks", Severity.Critical },
        { "hotcpu", "hot-threads", Severity.Warning },
        { "stackoverflow", "crash", Severity.Critical },
        { "failfast", "crash", Severity.Critical },
        { "assemblies", "assemblies", Severity.Warning },
        { "connpool", "connection-pool", Severity.Critical },
    };

    private static readonly Dictionary<string, string[]> Subjects = new()
    {
        ["threadpool"] = ["threadpool-starvation"],
        ["syncoverasync"] = ["sync-over-async", "async-stacks"],
        ["exceptions"] = ["exceptions"],
        ["finalizer"] = ["finalizer"],
        ["loh"] = ["loh-fragmentation"],
        ["httpclient"] = ["http-sockets"],
        ["timers"] = ["timers"],
        ["crash"] = ["exceptions"],
        ["strings"] = ["duplicate-strings"],
        ["events"] = ["event-handlers"],
        ["pinned"] = ["gc-handles"],
        ["threads"] = ["thread-count"],
        ["asynclock"] = ["async-locks"],
        ["hotcpu"] = ["hot-threads"],
        ["stackoverflow"] = ["crash"],
        ["failfast"] = ["crash"],
        ["assemblies"] = ["assemblies"],
        ["connpool"] = ["connection-pool"],
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Scenario_leads_with_its_analyzer_and_matches_golden(string scenario, string analyzer, Severity severity)
    {
        (Diagnosis d, ThreadGroupsResult groups) = await Golden.AnalyzeAsync(scenario);

        Finding top = d.Findings[0];
        Assert.Equal(analyzer, top.Analyzer);
        Assert.Equal(severity, top.Severity);
        Assert.Equal(top.Id, d.Verdict.FindingId);
        Assert.NotEmpty(top.NextSteps);
        Assert.NotEmpty(top.Evidence);

        string rendered = Golden.Render(d, groups, f => Subjects[scenario].Contains(f.Analyzer));
        Golden.Assert(scenario, scenario == "hotcpu" ? Golden.AnyNumberOfImportThreads(rendered) : rendered);
    }

    [Fact]
    public async Task Thread_pool_queue_is_read_from_the_heap()
    {
        (Diagnosis d, _) = await Golden.AnalyzeAsync("threadpool");
        Vital vital = d.Vitals.Single(v => v.Key == "threadPool");
        Assert.Equal("24/24", vital.Value);
        int queued = int.Parse(Regex.Match(vital.Detail, @"([\d,]+) queued").Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        Assert.True(queued >= 200, $"Expected at least the 200 work items the scenario queues, read {queued}.");
    }

    /// <summary>
    /// The false-positive corpus: healthy processes that look suspicious to a naive count. Nothing
    /// may rise to a warning, and each matches its golden so wording changes show up in review.
    /// </summary>
    [Theory]
    [InlineData("idle-factory")]
    [InlineData("after-burst")]
    public async Task Healthy_scenarios_raise_nothing_above_info(string scenario)
    {
        (Diagnosis d, ThreadGroupsResult groups) = await Golden.AnalyzeAsync(scenario);
        Assert.DoesNotContain(d.Findings, f => f.Severity >= Severity.Warning);
        Assert.True(d.Verdict.Severity <= Severity.Info, $"Verdict was {d.Verdict.Severity}: {d.Verdict.Headline}");
        // The last digit of what is still referenced differs from capture to capture.
        Golden.Assert(scenario, Regex.Replace(Golden.Render(d, groups), @"(\d\.\d)\d MB of it", "$1x MB of it"));
    }

    /// <summary>Once the GC takes a leaked <c>SqlConnection</c>, only a dead weak reference says it was a leak.</summary>
    [Fact]
    public async Task Leaked_connections_are_still_leaks_after_the_gc_takes_them()
    {
        (Diagnosis d, _) = await Golden.AnalyzeAsync("connpool-collected");
        Finding finding = d.Findings.Single(f => f.Analyzer == "connection-pool");
        Assert.Contains("6 leaked", finding.Why);
        Assert.DoesNotContain("no owner", finding.Why);
        Assert.Contains(finding.NextSteps, s => s.StartsWith("6 connections were opened and never closed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Busy_async_server_is_not_reported_idle()
    {
        // 200 requests await a downstream call that never answers: no thread shows them, the heap does.
        (Diagnosis d, _) = await Golden.AnalyzeAsync("httpclient");
        Assert.True(Golden.Captures.TryGetValue(d, out CaptureState? capture));
        Assert.Equal(DumpDebugger.Analysis.Findings.CaptureActivity.Busy, capture.Activity);
        Assert.True(capture.RequestsInFlight >= 200, $"Expected the 200 suspended requests, read {capture.RequestsInFlight}.");
        Assert.True(capture.OutboundHttp >= 200, $"Expected the 200 outbound calls, read {capture.OutboundHttp}.");
    }

    /// <summary>The golden leaves the number of import threads out, because a capture can miss some.</summary>
    [Fact]
    public async Task Hot_threads_finds_most_of_the_four_import_threads()
    {
        (Diagnosis d, _) = await Golden.AnalyzeAsync("hotcpu");
        Finding regex = Assert.Single(d.Findings, f => f.Id.StartsWith("cpu.regex.", StringComparison.Ordinal));
        Assert.InRange(regex.Evidence.Count(e => e.Kind == EntityKind.Thread), 2, 4);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Recursion_is_found_as_the_shortest_repeating_run_of_frames(int period)
    {
        string[] top = new[] { "[HelperMethodFrame]", "String.Concat" };
        string[] cycle = Enumerable.Range(0, period).Select(i => $"Tree.Visit{i}").ToArray();
        List<string> frames = top.Concat(Enumerable.Range(0, 120).Select(i => cycle[i % period])).Append("Program.Main").ToList();

        Assert.Equal((2, period), DumpDebugger.Analysis.Findings.CrashCauseAnalyzer.FindRecursion(frames));
    }

    [Fact]
    public void An_ordinary_stack_is_not_recursion()
    {
        List<string> frames = Enumerable.Range(0, 60).Select(i => $"Pipeline.Step{i}").ToList();
        Assert.Null(DumpDebugger.Analysis.Findings.CrashCauseAnalyzer.FindRecursion(frames));
        Assert.Null(DumpDebugger.Analysis.Findings.CrashCauseAnalyzer.FindRecursion(["A.Run", "A.Run", "A.Run", "Program.Main"]));
    }

    [Theory]
    [InlineData(0xC0000005u, "an access violation")]
    [InlineData(0xC00000FDu, "a stack overflow")]
    [InlineData(0xC0000374u, "heap corruption")]
    [InlineData(0xC0000139u, "a native exception")]
    [InlineData(0x80000003u, null)] // a breakpoint: a snapshot, not a crash
    [InlineData(0x00000000u, null)]
    public void Native_exception_codes_are_named(uint code, string? expected) =>
        Assert.Equal(expected, DumpDebugger.Analysis.Findings.CrashCauseAnalyzer.NativeExceptionName(code));

    [Theory]
    [InlineData("4DE0FF15EEE61C00", true)]   // call qword ptr [rip+disp]
    [InlineData("000000E810203040", true)]   // call rel32
    [InlineData("909090909090FFD0", true)]   // call rax
    [InlineData("3F00009066666666", false)]  // padding in front of a stub, not a call
    public void A_return_address_is_one_that_follows_a_call(string bytesBefore, bool expected) =>
        Assert.Equal(expected, DumpDebugger.Analysis.Findings.CrashCauseAnalyzer.FollowsCall(Convert.FromHexString(bytesBefore), DumpDebugger.Core.Dump.DumpArchitecture.X64));

    [Theory]
    [InlineData("System.Text.RegularExpressions.RegexInterpreter.Backtrack", "Regex")]
    [InlineData("System.Collections.Generic.Dictionary<System.String, System.Int32>.FindValue", "Dictionary")]
    [InlineData("System.Collections.Hashtable.get_Item", "Dictionary")]
    [InlineData("System.Threading.SpinWait.SpinOnceCore", "Spin")]
    [InlineData("System.Linq.Enumerable.Sum", "None")]
    public void Framework_frames_on_a_running_thread_name_the_usual_cpu_culprits(string frame, string expected) =>
        Assert.Equal(expected, DumpDebugger.Analysis.Findings.HotThreadAnalyzer.Classify([null, frame]).ToString());
}
