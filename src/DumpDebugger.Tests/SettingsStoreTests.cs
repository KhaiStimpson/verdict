using System.Text.Json.Nodes;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Mcp;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

public class SettingsStoreTests
{
    private static (string Settings, string Legacy) Paths(TempDirectory dir)
    {
        string legacy = Directory.CreateDirectory(Path.Combine(dir.Path, "DumpDebugger")).FullName;
        return (Path.Combine(dir.Path, "Sagaro", "Verdict", "settings.json"), legacy);
    }

    [Fact]
    public void A_fresh_install_gets_the_standard_defaults_in_PascalCase()
    {
        using TempDirectory dir = new();
        (string file, string legacy) = Paths(dir);

        AppSettings settings = new SettingsStore(file, legacy).Load();

        Assert.Equal(new AppSettings(ThemePreference.System, ReducedMotionPreference.System, 360, ThemeMigrated: false), settings);
        JsonObject json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal("System", (string?)json["Theme"]);
        Assert.Equal("System", (string?)json["ReducedMotion"]);
        Assert.Equal(360, (int?)json["InspectorWidth"]);
        Assert.Null(json["Mcp"]);
    }

    [Fact]
    public async Task The_old_mcp_and_symbol_settings_carry_over_and_the_old_files_stay()
    {
        using TempDirectory dir = new();
        (string file, string legacy) = Paths(dir);

        // What the pre-Sagaro build wrote: a port, a token and two folders.
        McpSettingsStore old = new(Path.Combine(dir.Path, "old-settings.json"));
        await old.SaveAsync(new McpSettings(true, 48123, true, "tok_carried_over_0123456789abcdefghijklmn"));
        JsonObject oldMcp = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(dir.Path, "old-settings.json")))!["Mcp"]!.AsObject();
        await File.WriteAllTextAsync(Path.Combine(legacy, "mcp.json"), new JsonObject
        {
            ["enabled"] = true,
            ["port"] = 48123,
            ["allowDacDownload"] = true,
            ["token"] = (string?)oldMcp["Token"],
        }.ToJsonString());
        await File.WriteAllTextAsync(Path.Combine(legacy, "symbols.json"), """{"symbolPaths":["C:\\pdbs"],"sourcePaths":["C:\\src"]}""");

        new SettingsStore(file, legacy).Load();

        McpSettings mcp = new McpSettingsStore(file).Load();
        Assert.Equal(48123, mcp.Port);
        Assert.True(mcp.Enabled);
        Assert.True(mcp.AllowDacDownload);
        Assert.Equal("tok_carried_over_0123456789abcdefghijklmn", mcp.Token);
        SymbolSettings symbols = new SymbolSettingsStore(file).Load();
        Assert.Equal(["C:\\pdbs"], symbols.SymbolPaths);
        Assert.Equal(["C:\\src"], symbols.SourcePaths);
        Assert.True(File.Exists(Path.Combine(legacy, "mcp.json")));
        Assert.True(File.Exists(Path.Combine(legacy, "symbols.json")));
    }

    [Fact]
    public void Recents_and_other_data_do_not_carry_over()
    {
        using TempDirectory dir = new();
        (string file, string legacy) = Paths(dir);
        File.WriteAllText(Path.Combine(legacy, "recents.json"), "[]");

        new SettingsStore(file, legacy).Load();

        Assert.Equal(["settings.json"], Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_second_run_does_not_migrate_again()
    {
        using TempDirectory dir = new();
        (string file, string legacy) = Paths(dir);
        await new SettingsStore(file, legacy).UpdateAsync(new SettingsPatch(Theme: ThemePreference.Light));

        // An old file that appears later must not overwrite what the user has chosen since.
        await File.WriteAllTextAsync(Path.Combine(legacy, "symbols.json"), """{"symbolPaths":["C:\\late"],"sourcePaths":[]}""");
        SettingsStore again = new(file, legacy);

        Assert.Equal(ThemePreference.Light, again.Load().Theme);
        Assert.Empty(new SymbolSettingsStore(file).Load().SymbolPaths);
    }

    [Fact]
    public async Task A_patch_changes_only_its_fields_and_keeps_the_sections()
    {
        using TempDirectory dir = new();
        (string file, _) = Paths(dir);
        SettingsStore store = new(file);
        await new SymbolSettingsStore(file).SaveAsync(new SymbolSettings(["C:\\pdbs"], []));

        AppSettings saved = await store.UpdateAsync(new SettingsPatch(ReducedMotion: ReducedMotionPreference.On, InspectorWidth: 120, ThemeMigrated: true));

        Assert.Equal(ThemePreference.System, saved.Theme);
        Assert.Equal(ReducedMotionPreference.On, saved.ReducedMotion);
        Assert.Equal(SettingsStore.MinInspectorWidth, saved.InspectorWidth);
        Assert.True(saved.ThemeMigrated);
        Assert.Equal(["C:\\pdbs"], new SymbolSettingsStore(file).Load().SymbolPaths);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_right_now_is_not_replaced_with_defaults()
    {
        using TempDirectory dir = new();
        (string file, _) = Paths(dir);
        await new SymbolSettingsStore(file).SaveAsync(new SymbolSettings(["C:\\pdbs"], []));
        string before = await File.ReadAllTextAsync(file);

        // Another program holds it: reading fails, though replacing it would work.
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => new SettingsStore(file).UpdateAsync(new SettingsPatch(Theme: ThemePreference.Dark)));
            Assert.Equal(McpSettings.DefaultPort, new McpSettingsStore(file).Load().Port); // starting up still works
        }

        Assert.Equal(before, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Changes_wait_for_a_busy_file_without_blocking_and_apply_in_order()
    {
        using TempDirectory dir = new();
        (string file, _) = Paths(dir);
        new SettingsStore(file).Load();

        Task<AppSettings> first, second;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            first = new SettingsStore(file).UpdateAsync(new SettingsPatch(Theme: ThemePreference.Dark, InspectorWidth: 420));
            second = new SettingsStore(file).UpdateAsync(new SettingsPatch(Theme: ThemePreference.Light));
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }

        await first;
        AppSettings saved = await second;
        Assert.Equal(ThemePreference.Light, saved.Theme);
        Assert.Equal(420, saved.InspectorWidth);
    }

    [Theory]
    [InlineData("360.5", 360)]
    [InlineData("1e300", 4000)]
    [InlineData("\"wide\"", 360)]
    public void An_odd_inspector_width_does_not_stop_the_app_starting(string width, int expected)
    {
        using TempDirectory dir = new();
        (string file, _) = Paths(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $$"""{"InspectorWidth":{{width}}}""");

        Assert.Equal(expected, new SettingsStore(file).Load().InspectorWidth);
    }

    [Fact]
    public void An_unreadable_file_falls_back_to_the_defaults()
    {
        using TempDirectory dir = new();
        (string file, _) = Paths(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ not json");

        Assert.Equal(ThemePreference.System, new SettingsStore(file).Load().Theme);
    }
}
