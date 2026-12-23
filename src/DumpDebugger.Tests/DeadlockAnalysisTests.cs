using System.Diagnostics;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

[Collection(WorkspaceCollection.Name)]
public class DeadlockAnalysisTests
{
    [Fact]
    public async Task Deadlock_fixture_matches_golden_findings()
    {
        (Diagnosis d, ThreadGroupsResult groups) = await Golden.AnalyzeAsync("deadlock");
        Golden.Assert("deadlock", Golden.Render(d, groups));
    }

    [Fact]
    public async Task Bridge_streams_the_diagnosis_after_open_and_caches_it_in_the_workspace()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        string workspaceDir = dump + Workspace.SidecarExtension;
        if (Directory.Exists(workspaceDir))
        {
            Directory.Delete(workspaceDir, recursive: true);
        }

        await using (BridgeHarness bridge = new())
        {
            Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            DumpOpened opened = await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
            Assert.False(opened.CachedAnalysis);
            await bridge.Server.AnalysisTask!.WaitAsync(TimeSpan.FromSeconds(60));

            // R2 done-when: open → verdict in under 5 s on the fixture (worker start included).
            Assert.True(clock.Elapsed < Repo.Within(seconds: 5), $"Open to verdict took {clock.Elapsed.TotalSeconds:F1}s.");

            AnalysisState state = await bridge.CallAsync<AnalysisState>("analysis.get");
            Assert.NotNull(state.Diagnosis);
            Assert.True(state.Diagnosis!.Complete);
            Assert.Contains(bridge.Notifications, n => n.Method == "analysis.updated");

            ThreadGroupsResult groups = await bridge.CallAsync<ThreadGroupsResult>("threads.groups", new { groupBy = "stack", state = "blocked" });
            Assert.Contains(groups.Groups, g => g.InDeadlock);
        }

        await using (BridgeHarness bridge = new())
        {
            DumpOpened reopened = await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
            Assert.True(reopened.CachedAnalysis);
            AnalysisState state = await bridge.CallAsync<AnalysisState>("analysis.get");
            Assert.True(state.Diagnosis!.FromCache);
        }
    }
}
