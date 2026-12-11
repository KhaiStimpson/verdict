namespace DumpDebugger.Session;

/// <summary>Per-user locations for state that isn't tied to one dump (recents, WebView2 profile).</summary>
public static class AppPaths
{
    /// <summary>
    /// Test-only override for <see cref="SettingsRoot"/> (and, from the data-root move, every
    /// other per-user folder), so screenshot and test runs never touch the user's own settings.
    /// </summary>
    public const string RootOverrideVariable = "SAGARO_VERDICT_DATA_ROOT";

    private static readonly string? Override = Environment.GetEnvironmentVariable(RootOverrideVariable) is { Length: > 0 } o
        ? Path.GetFullPath(o)
        : null;

    /// <summary>Deprecated: pre-Sagaro location, read once for settings migration.</summary>
    public static string LegacyRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DumpDebugger");

    /// <summary>Where settings.json lives: %LOCALAPPDATA%\Sagaro\Verdict (Sagaro app standard §6).</summary>
    public static string SettingsRoot { get; set; } = Override ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sagaro", "Verdict");

    public static string DataRoot { get; set; } = Override ?? LegacyRoot;

    public static string Ensure(string relative)
    {
        var path = Path.Combine(DataRoot, relative);
        Directory.CreateDirectory(path);
        return path;
    }
}
