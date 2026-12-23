using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Mcp;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>What the session layer does when files are locked, analysis stops early or calls overlap.</summary>
[Collection(WorkspaceCollection.Name)]
public class SessionRobustnessTests
{
    private static readonly DumpSummary Summary = new("a.dmp", "a.dmp", 1, ".NET 10.0", "x64", 1, "app.exe", null);

    private static HeapSnapshot Snapshot(TypeStat[] types, SnapshotFinding[] findings) =>
        new(HeapSnapshot.CurrentSchemaVersion, Summary, null, 0, 0, 0, 0, types, [], findings, []);

    [Fact]
    public void Compare_adds_up_types_of_one_name_and_survives_repeated_finding_ids()
    {
        const long mb = 1024 * 1024;
        SnapshotFinding[] findings =
        [
            new("async.suspended.A", "async-stacks", Severity.Info, "first"),
            new("async.suspended.A", "async-stacks", Severity.Info, "second"),
        ];
        HeapSnapshot a = Snapshot([new("Contoso.Plugin", 10, mb), new("Contoso.Plugin", 5, mb)], findings);
        HeapSnapshot b = Snapshot([new("Contoso.Plugin", 30, 4 * mb), new("Contoso.Plugin", 20, 3 * mb)], findings);

        CompareResult result = CompareEngine.Compare(a, b, bIsOpen: false);

        TypeDelta delta = Assert.Single(result.Types);
        Assert.Equal((15, 50, 5 * mb), (delta.CountA, delta.CountB, delta.SizeDelta));
        Assert.Equal(FindingChange.Persisting, Assert.Single(result.Findings).Change);
    }

    [Fact]
    public async Task A_run_that_was_stopped_early_is_not_kept_as_the_compare_snapshot()
    {
        string dump = await FixtureDumps.GetAsync("leak");
        if (Directory.Exists(dump + Workspace.SidecarExtension))
        {
            Directory.Delete(dump + Workspace.SidecarExtension, recursive: true);
        }

        TaskCompletionSource partial = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using DumpSession session = await DumpSession.OpenAsync(dump, new DumpSessionHooks(Notify: (method, _) =>
        {
            if (method == "analysis.updated")
            {
                partial.TrySetResult();
            }

            return Task.CompletedTask;
        }), CancellationToken.None);
        await partial.Task.WaitAsync(TimeSpan.FromSeconds(30));
        session.CancelAnalysis();
        await session.AnalysisTask!.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(session.Latest!.Complete);

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => session.GetSnapshotAsync(CancellationToken.None));

        Assert.Contains("didn't finish", error.Message);
        Assert.False(session.Workspace.HasSnapshot);
    }

    [Fact]
    public async Task Comparing_a_file_that_is_not_a_dump_leaves_nothing_beside_it()
    {
        using TempDirectory dir = new();
        string file = Path.Combine(dir.Path, "notes.txt");
        await File.WriteAllTextAsync(file, "not a dump");

        await Assert.ThrowsAnyAsync<Exception>(() => DumpComparer.CompareAsync(file, file, [], null, null, CancellationToken.None));

        Assert.Equal([file], Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public async Task A_dump_still_opens_when_recents_cannot_be_written()
    {
        string recents = Path.Combine(AppPaths.Ensure(""), "recents.json");
        string dump = await FixtureDumps.GetAsync("deadlock");
        File.Delete(recents);
        Directory.CreateDirectory(recents); // nothing can replace a folder with a file
        try
        {
            await using BridgeHarness bridge = new();
            DumpOpened opened = await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
            Assert.Equal(dump, opened.Metadata.DumpPath);
        }
        finally
        {
            Directory.Delete(recents);
        }
    }

    [Fact]
    public async Task Opening_a_dump_while_recents_are_busy_keeps_the_others()
    {
        string recents = Path.Combine(AppPaths.Ensure(""), "recents.json");
        string dump = await FixtureDumps.GetAsync("deadlock");
        RecentDump other = new("C:\\dumps\\other.dmp", "other.dmp", "C:\\dumps", DateTimeOffset.UnixEpoch, null, "x64", 1, null, null, false, false);
        await File.WriteAllTextAsync(recents, JsonSerializer.Serialize(new[] { other }, ContractJson.Indented));

        // Another program reads it, and lets go just before the list would be written back.
        using FileStream busy = File.Open(recents, FileMode.Open, FileAccess.Read, FileShare.None);
        await using BridgeHarness bridge = new(new HostRpcServerOptions(Clock: new ReleasingClock(busy)));

        DumpOpened opened = await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });

        Assert.Equal(dump, opened.Metadata.DumpPath);
        await busy.DisposeAsync();
        Assert.Contains(await bridge.CallAsync<List<RecentDump>>("recents.list"), r => r.Path == other.Path);
    }

    [Fact]
    public async Task Recents_wait_for_a_busy_file_and_then_keep_every_row()
    {
        using TempDirectory dir = new();
        string file = Path.Combine(dir.Path, "recents.json");
        RecentsStore store = new(file);
        await store.TouchAsync(new DumpMetadata(Path.Combine(dir.Path, "a.dmp"), 1, DumpArchitecture.X64, true, false, null, "app.exe", 1, [], 0, 0), null);

        Task touch;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            touch = store.TouchAsync(new DumpMetadata(Path.Combine(dir.Path, "b.dmp"), 1, DumpArchitecture.X64, true, false, null, "app.exe", 1, [], 0, 0), null);
            Assert.False(touch.IsCompleted);
        }

        await touch;
        Assert.Equal(["b.dmp", "a.dmp"], (await store.ListAsync()).Select(r => r.FileName));
    }

    [Fact]
    public async Task Recents_with_an_empty_row_still_take_a_new_one()
    {
        using TempDirectory dir = new();
        string file = Path.Combine(dir.Path, "recents.json");
        await File.WriteAllTextAsync(file, """[null, {"path": ""}]""");
        RecentsStore store = new(file);

        await store.TouchAsync(new DumpMetadata(Path.Combine(dir.Path, "a.dmp"), 1, DumpArchitecture.X64, true, false, null, "app.exe", 1, [], 0, 0), null);

        Assert.Equal("a.dmp", Assert.Single(await store.ListAsync()).FileName);
    }

    [Fact]
    public async Task Recents_keep_the_newest_twenty()
    {
        using TempDirectory dir = new();
        RecentsStore store = new(Path.Combine(dir.Path, "recents.json"));
        for (int i = 0; i < 25; i++)
        {
            await store.TouchAsync(new DumpMetadata(Path.Combine(dir.Path, $"{i}.dmp"), 1, DumpArchitecture.X64, true, false, null, "app.exe", 1, [], 0, 0), null);
        }

        Assert.Equal(Enumerable.Range(5, 20).Reverse().Select(i => $"{i}.dmp"), (await store.ListAsync()).Select(r => r.FileName));
        Assert.Equal(["recents.json"], Directory.GetFiles(dir.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Recents_say_when_a_dump_was_opened()
    {
        using TempDirectory dir = new();
        DateTimeOffset opened = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        RecentsStore store = new(Path.Combine(dir.Path, "recents.json"), new FixedClock(opened));
        await store.TouchAsync(new DumpMetadata(Path.Combine(dir.Path, "a.dmp"), 1, DumpArchitecture.X64, true, false, null, "app.exe", 1, [], 0, 0), null);
        Assert.Equal(opened, Assert.Single(await store.ListAsync()).OpenedAt);
    }

    [Fact]
    public async Task Closing_every_agent_dump_also_closes_one_that_is_still_opening()
    {
        string dump = await FixtureDumps.GetAsync("deadlock");
        await using DumpRegistry registry = new(() => null);

        Task<DumpHandle> opening = registry.OpenAsync(dump, CancellationToken.None);
        await registry.CloseAllAsync();
        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => opening);

        Assert.Empty(registry.List());
        Assert.False((await registry.OpenAsync(dump, CancellationToken.None)).IsApp); // it can be used again afterwards
    }

    [Theory]
    [InlineData(0, 2, 10, "Showing 1-2 of 10 types. Pass offset=2 for the next page.")]
    [InlineData(8, 2, 10, "Showing 9-10 of 10 types (end of list).")]
    [InlineData(50, 0, 10, "No more types: offset 50 is past the last of 10.")]
    [InlineData(0, 0, 0, "No types.")]
    public void Paging_describes_the_page_it_shows(int offset, int shown, int total, string expected)
    {
        StringBuilder sb = new();
        Fmt.Paging(sb, offset, shown, total, "types");
        Assert.Equal(expected, sb.ToString().TrimEnd());
    }

    [Theory]
    [InlineData(0, 3, 3, "ELEMENTS 0-2 of 3")]
    [InlineData(0, 100, 1500, "ELEMENTS 0-99 of 1,500 (pass elementOffset=100 for more)")]
    [InlineData(0, 0, 0, "ELEMENTS none")]
    [InlineData(20, 0, 3, "ELEMENTS none at offset 20 of 3")]
    public void An_element_range_is_never_backwards(int offset, int shown, int total, string expected) =>
        Assert.Equal(expected, Fmt.Elements(offset, shown, total));

    [Fact]
    public void The_package_manifests_carry_the_product_version()
    {
        string version = System.Xml.Linq.XDocument.Load(Repo.Path("Directory.Build.props")).Descendants("Version").Single().Value;
        foreach (string manifest in new[] { "Package.appxmanifest", "app.manifest" })
        {
            XDocument xml = System.Xml.Linq.XDocument.Load(Repo.Path("src", "DumpDebugger.Host", manifest));
            XElement identity = xml.Descendants().First(e => e.Name.LocalName is "Identity" or "assemblyIdentity");
            Assert.Equal($"{version}.0", identity.Attributes().Single(a => a.Name.LocalName.Equals("version", StringComparison.OrdinalIgnoreCase)).Value);
        }
    }

    /// <summary>Recents ask for the time after reading the list and before writing it.</summary>
    private sealed class ReleasingClock(IDisposable held) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            held.Dispose();
            return DateTimeOffset.UnixEpoch;
        }
    }
}
