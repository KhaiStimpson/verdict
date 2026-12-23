using DumpDebugger.Core.Contracts;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>Shares the deadlock fixture's workspace sidecar with other tests, so they run one at a time.</summary>
[Collection(WorkspaceCollection.Name)]
public class PinsAndReportTests
{
    [Fact]
    public async Task Reopening_a_dump_restores_its_pins_and_notes()
    {
        var dump = await FixtureDumps.GetAsync("deadlock");
        await using (var bridge = new BridgeHarness())
        {
            await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
            foreach (var existing in await bridge.CallAsync<List<Pin>>("pins.list"))
            {
                await bridge.CallAsync("pins.remove", new { uri = existing.Uri });
            }

            await bridge.CallAsync("pins.upsert", new { uri = "thread/47", kind = "thread", label = "#47", note = (string?)null });
            var pins = await bridge.CallAsync<List<Pin>>("pins.upsert", new { uri = "thread/47", kind = "thread", label = "#47", note = "Line 118, lock taken inside foreach." });
            Assert.Single(pins);
            await bridge.CallAsync("pins.upsert", new { uri = "finding/deadlock.cycle.1", kind = "finding", label = "Deadlock", note = "Root cause." });
            await bridge.CallAsync("dump.close");
        }

        await using (var bridge = new BridgeHarness())
        {
            await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });
            var restored = await bridge.CallAsync<List<Pin>>("pins.list");
            Assert.Equal(2, restored.Count);
            Assert.Equal("Line 118, lock taken inside foreach.", restored.Single(p => p.Uri == "thread/47").Note);
            Assert.True(File.Exists(Path.Combine(dump + Workspace.SidecarExtension, "pins.json")));
        }
    }

    [Fact]
    public async Task Editing_a_pin_keeps_when_it_was_made()
    {
        var dump = await FixtureDumps.GetAsync("deadlock");
        var clock = new FixedClock(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero));
        await using var bridge = new BridgeHarness(new HostRpcServerOptions(Clock: clock));
        await bridge.CallAsync<DumpOpened>("dump.open", new { path = dump });

        var pin = new { uri = "thread/9001", kind = "thread", label = "#9001", note = "" };
        var made = (await bridge.CallAsync<List<Pin>>("pins.upsert", pin)).Single(p => p.Uri == pin.uri);
        clock.Now += TimeSpan.FromHours(1);
        var edited = (await bridge.CallAsync<List<Pin>>("pins.upsert", pin)).Single(p => p.Uri == pin.uri);
        await bridge.CallAsync("pins.remove", new { pin.uri });

        Assert.Equal((clock.Now - TimeSpan.FromHours(1), clock.Now - TimeSpan.FromHours(1)), (made.CreatedAt, made.UpdatedAt));
        Assert.Equal((made.CreatedAt, clock.Now), (edited.CreatedAt, edited.UpdatedAt));
    }

    [Fact]
    public void Pins_saved_with_half_escaped_uris_still_match()
    {
        var folder = Directory.CreateTempSubdirectory("dd-pins-");
        try
        {
            var workspace = Workspace.For(Path.Combine(folder.FullName, "app.dmp"));
            var uri = EntityUri.Request("GET /Orders(all)/it's*!");
            var then = DateTimeOffset.UnixEpoch;
            workspace.Write("pins.json", new List<Pin>
            {
                new("request/GET%20%2FOrders(all)%2Fit's*!", EntityKind.Request, "a", "Ask Sam.", then, then),
                new(uri, EntityKind.Request, "a", "", then, then.AddDays(1)),
                new("thread/47", EntityKind.Thread, "#47", "", then, then),
            });

            var pins = HostRpcServer.ReadPins(workspace);

            // The same string is asserted in web/src/entities.test.ts.
            Assert.Equal("request/GET%20%2FOrders%28all%29%2Fit%27s%2A%21", uri);
            Assert.Equal([uri, "thread/47"], pins.Select(p => p.Uri));
            Assert.Equal("Ask Sam.", pins[0].Note);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Report_save_writes_the_file_the_user_picked()
    {
        var target = Path.Combine(Path.GetTempPath(), $"dd-report-{Guid.NewGuid():N}.html");
        var platform = new HeadlessPlatform { NextSavePath = target };
        string? response = null;
        await using var server = new HostRpcServer(platform, json =>
        {
            response = json;
            return Task.CompletedTask;
        });

        await server.HandleWebMessageAsync("""{"id":"1","method":"report.save","params":{"format":"html","fileName":"incident","content":"<!doctype html><p>ok</p>"}}""");

        Assert.Contains(target.Replace("\\", "\\\\"), response);
        Assert.Equal("<!doctype html><p>ok</p>", File.ReadAllText(target));
        File.Delete(target);
    }
}
