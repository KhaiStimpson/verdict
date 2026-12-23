using DumpDebugger.Analysis;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Locks;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Tests;

/// <summary>Decoding and reachability on the <c>inspector</c> scenario, whose objects are the awkward cases.</summary>
public class ObjectInspectorTests
{
    private static async Task WithExplorerAsync(Action<ObjectExplorer> test)
    {
        using DumpIndex index = await DumpIndex.OpenAsync(await FixtureDumps.GetAsync("inspector"));
        test(await index.EnsureExplorerAsync(null, CancellationToken.None));
    }

    private static int Only(ObjectExplorer explorer, string typeName) =>
        Assert.Single(Enumerable.Range(0, explorer.Index.Count), i => explorer.Index.TypeOf(i).Name == typeName);

    private static ObjectView Specimen(ObjectExplorer explorer) =>
        explorer.Inspect(new ObjectQuery(explorer.Index.Addresses[Only(explorer, "Contoso.Inspector.Specimen")]));

    [Fact]
    public async Task A_hole_in_the_heap_does_not_hide_the_objects_after_it()
    {
        using DumpIndex index = await DumpIndex.OpenAsync(await FixtureDumps.GetAsync("torn-heap"));
        ObjectExplorer explorer = await index.EnsureExplorerAsync(null, CancellationToken.None);
        int Orders(string type) => Enumerable.Range(0, explorer.Index.Count).Count(i => explorer.Index.TypeOf(i).Name == type);

        Assert.Equal(1000, Orders("Contoso.Torn.OrderBefore"));
        Assert.Equal(1000, Orders("Contoso.Torn.OrderAfter"));
    }

    [Fact]
    public async Task A_hole_in_the_heap_does_not_hide_what_a_thread_points_into()
    {
        // Threads are read before the heap walk, so nothing has found a way past the hole yet.
        using DumpIndex index = await DumpIndex.OpenAsync(await FixtureDumps.GetAsync("torn-heap"));
        (IReadOnlyList<ThreadRecord> threads, _) = await index.EnsureThreadsAsync(CancellationToken.None);
        Assert.Contains(threads.SelectMany(t => t.Roots), r => r.TypeName == "Contoso.Torn.HeldFromInside");
    }

    [Theory]
    [InlineData("Grid", "[0,0]=1 [0,1]=2 [0,2]=3 [1,0]=4 [1,1]=5 [1,2]=6")]
    [InlineData("Names", "[0,0]=\"a\" [0,1]=\"b\" [1,0]=\"c\" [1,1]=\"d\"")]
    public Task A_two_dimensional_array_lists_its_elements_not_its_bounds(string field, string expected) => WithExplorerAsync(explorer =>
    {
        ulong address = Specimen(explorer).Fields.Single(f => f.Name == field).Address!.Value;
        IReadOnlyList<FieldValue> elements = explorer.Inspect(new ObjectQuery(address)).Elements!;
        Assert.Equal(expected, string.Join(' ', elements.Select(e => $"{e.Name}={e.Display}")));
    });

    [Theory]
    [InlineData("Utc", "2026-03-04 05:06:07Z")]
    [InlineData("Local", "2026-03-04 05:06:07 (local)")]
    [InlineData("Unspecified", "2026-03-04 05:06:07")]
    public Task A_date_only_claims_utc_when_it_is(string field, string expected) => WithExplorerAsync(explorer =>
        Assert.Equal(expected, Specimen(explorer).Fields.Single(f => f.Name == field).Display));

    [Fact]
    public Task A_set_does_not_count_removed_items() => WithExplorerAsync(explorer =>
        Assert.Contains("(3 items)", Specimen(explorer).Fields.Single(f => f.Name == "Set").Display));

    [Theory]
    [InlineData("Contoso.Inspector.AttachedValue")] // a ConditionalWeakTable value
    [InlineData("Contoso.Inspector.InteriorOwner")] // only a ref local points inside it
    public Task An_object_the_gc_would_keep_is_not_called_garbage(string typeName) => WithExplorerAsync(explorer =>
    {
        int i = Only(explorer, typeName);
        Assert.True(explorer.Index.LivenessKnown);
        Assert.True(explorer.Index.IsLive(i));
        RootPathsResult roots = explorer.FindRoots(new RootsQuery(explorer.Index.Addresses[i], RootPathMode.Shortest), CancellationToken.None);
        Assert.False(roots.Unrooted, roots.Explanation);
    });

    [Fact]
    public async Task Long_strings_that_only_share_an_opening_are_not_duplicates()
    {
        (Diagnosis diagnosis, _) = await Golden.AnalyzeAsync("inspector");
        Assert.DoesNotContain(diagnosis.Findings, f => f.Analyzer == "duplicate-strings");
    }

    [Fact]
    public async Task New_symbol_folders_also_refresh_where_a_lock_was_taken()
    {
        using DumpIndex index = await DumpIndex.OpenAsync(await FixtureDumps.GetAsync("deadlock"));
        (_, LockModel locks) = await index.EnsureThreadsAsync(CancellationToken.None);
        LockRecord held = locks.Locks.Values.First(l => l.AcquiredAt is not null);
        string? expected = held.AcquiredAt;
        held.AcquiredAt = "text from before the change";

        await index.ConfigureSymbolsAsync(new SymbolSettings([], []), CancellationToken.None);

        Assert.Equal(expected, held.AcquiredAt);
    }

    [Fact]
    public void A_repeated_finding_id_gets_a_number_and_the_first_keeps_its_own()
    {
        Assert.Equal("async.suspended.A", AnalysisPipeline.UniqueId("async.suspended.A", new HashSet<string>()));
        Assert.Equal("async.suspended.A.3", AnalysisPipeline.UniqueId("async.suspended.A", new HashSet<string> { "async.suspended.A", "async.suspended.A.2" }));
    }

    [Fact]
    public async Task Inspecting_an_object_during_the_heap_walk_does_not_turn_garbage_into_findings()
    {
        using DumpIndex index = await DumpIndex.OpenAsync(await FixtureDumps.GetAsync("after-burst"));
        Task<ObjectExplorer>? query = null;
        AnalysisPipeline pipeline = new(index, d =>
        {
            if (d.Stages.Any(s => s is { Id: "heap", Status: StageStatus.Running }))
            {
                query ??= Task.Run(() => index.EnsureExplorerAsync(null, CancellationToken.None));
            }

            return Task.CompletedTask;
        });

        Diagnosis diagnosis = await pipeline.RunAsync(true, CancellationToken.None);

        Assert.NotNull(query);
        await query!;
        Assert.DoesNotContain(diagnosis.Findings, f => f.Analyzer is "exceptions" or "duplicate-strings" or "event-handlers");
    }
}
