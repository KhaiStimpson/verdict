using System.Diagnostics;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

[Collection(WorkspaceCollection.Name)]
public class CompareTests
{
    [Fact]
    public async Task Leak_scenario_is_flagged_against_its_baseline_and_compares_from_cache()
    {
        string baseline = await FixtureDumps.GetAsync("leak-baseline");
        string current = await FixtureDumps.GetAsync("leak");
        foreach (string dump in new[] { baseline, current })
        {
            if (Directory.Exists(dump + Workspace.SidecarExtension))
            {
                Directory.Delete(dump + Workspace.SidecarExtension, recursive: true);
            }
        }

        // First run: the baseline has never been analyzed, so compare analyzes it once with a
        // temporary worker; the current dump is open and snapshots itself after analysis.
        CompareResult first;
        await using (BridgeHarness bridge = new())
        {
            await bridge.CallAsync<DumpOpened>("dump.open", new { path = current });
            first = await bridge.CallAsync<CompareResult>("compare.run", new { baselinePath = baseline }, TimeSpan.FromMinutes(3));
        }

        LeakSuspect suspect = first.LeakSuspects.First();
        Assert.Equal("Contoso.Orders.CartSnapshot", suspect.TypeName);
        Assert.Equal(5_000, suspect.CountA);
        Assert.Equal(120_000, suspect.CountB);
        Assert.Equal("static SessionStore.s_snapshots", suspect.DominantRoot);
        Assert.NotEmpty(suspect.SampleAddressesInB);
        Assert.Contains(first.Types, t => t.TypeName == "System.Byte[]" && t.SizeDelta > 50L * 1024 * 1024);
        Assert.True(first.B.IsOpen);

        // Second run: both snapshots are cached; nothing is open and no worker is started.
        Assert.True(File.Exists(Path.Combine(baseline + Workspace.SidecarExtension, "snapshot.json")));
        Assert.True(File.Exists(Path.Combine(current + Workspace.SidecarExtension, "snapshot.json")));
        await using (BridgeHarness bridge = new())
        {
            Stopwatch clock = Stopwatch.StartNew();
            CompareResult cached = await bridge.CallAsync<CompareResult>("compare.run", new { baselinePath = baseline, currentPath = current });
            Assert.True(clock.Elapsed < Repo.Within(seconds: 2), $"Cached compare took {clock.Elapsed.TotalSeconds:F1}s.");
            Assert.Null(bridge.Server.Session);
            Assert.Equal("Contoso.Orders.CartSnapshot", cached.LeakSuspects.First().TypeName);
            Assert.False(cached.B.IsOpen);
        }
    }
}
