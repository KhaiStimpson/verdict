using System.Text.Json;
using System.Text.Json.Nodes;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Mcp;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>
/// Files 0.2.0 wrote, kept literally in SavedFormats/. A newer build has to read them back whole:
/// a renamed property would silently lose people's pins, notes and settings. Don't regenerate
/// these files to make a test pass.
/// </summary>
public class SavedFormatTests
{
    [Fact]
    public void Pins_survive() => AssertKept<List<Pin>>("pins.json");

    [Fact]
    public void Recents_survive() => AssertKept<List<RecentDump>>("recents.json");

    [Fact]
    public void A_cached_diagnosis_survives() => AssertKept<Diagnosis>("diagnosis.json");

    [Fact]
    public void A_compare_snapshot_survives() => AssertKept<HeapSnapshot>("snapshot.json");

    [Fact]
    public void Settings_survive()
    {
        using TempDirectory dir = new();
        string file = Path.Combine(dir.Path, "settings.json");
        File.Copy(Saved("settings.json"), file);

        Assert.Equal(new AppSettings(ThemePreference.Dark, ReducedMotionPreference.On, 420, ThemeMigrated: true), new SettingsStore(file).Load());
        Assert.Equal(new McpSettings(true, 48123, true, "tok_saved"), new McpSettingsStore(file).Load());
        SymbolSettings symbols = new SymbolSettingsStore(file).Load();
        Assert.Equal(["C:\\pdbs"], symbols.SymbolPaths);
        Assert.Equal(["C:\\src"], symbols.SourcePaths);
    }

    [Fact]
    public async Task The_sections_are_written_under_the_names_they_are_read_from()
    {
        using TempDirectory dir = new();
        string file = Path.Combine(dir.Path, "settings.json");
        new SettingsStore(file).Load();
        await new SymbolSettingsStore(file).SaveAsync(new SymbolSettings(["C:\\pdbs"], ["C:\\src"]));
        await new McpSettingsStore(file).SaveAsync(new McpSettings(true, McpSettings.DefaultPort, false, "tok"));

        JsonNode saved = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        AssertContains(JsonNode.Parse("""{"SymbolPaths":["C:\\pdbs"],"SourcePaths":["C:\\src"]}""")!, saved["Symbols"], "Symbols");
        AssertContains(JsonNode.Parse("""{"Enabled":true,"Port":47600,"AllowDacDownload":false}""")!, saved["Mcp"], "Mcp");
        Assert.StartsWith(OperatingSystem.IsWindows() ? "dpapi:" : "plain:", (string?)saved["Mcp"]!["Token"]);
    }

    private static string Saved(string name) => Repo.Path("src", "DumpDebugger.Tests", "SavedFormats", name);

    private static void AssertKept<T>(string name)
    {
        string json = File.ReadAllText(Saved(name));
        AssertContains(JsonNode.Parse(json)!, JsonSerializer.SerializeToNode(ContractJson.Deserialize<T>(json), ContractJson.Options), name);
    }

    /// <summary>Everything in <paramref name="expected"/> is in <paramref name="actual"/>; new properties are fine.</summary>
    private static void AssertContains(JsonNode? expected, JsonNode? actual, string at)
    {
        switch (expected)
        {
            case JsonObject o:
                JsonObject target = Assert.IsType<JsonObject>(actual);
                foreach ((string key, JsonNode? value) in o)
                {
                    Assert.True(target.ContainsKey(key), $"{at}.{key} was lost.");
                    AssertContains(value, target[key], $"{at}.{key}");
                }

                break;
            case JsonArray a:
                JsonArray items = Assert.IsType<JsonArray>(actual);
                Assert.Equal(a.Count, items.Count);
                for (int i = 0; i < a.Count; i++)
                {
                    AssertContains(a[i], items[i], $"{at}[{i}]");
                }

                break;
            default:
                Assert.True(JsonNode.DeepEquals(expected, actual), $"{at}: expected {expected?.ToJsonString() ?? "null"}, got {actual?.ToJsonString() ?? "null"}.");
                break;
        }
    }
}
