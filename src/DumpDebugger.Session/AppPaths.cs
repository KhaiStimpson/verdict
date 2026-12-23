namespace DumpDebugger.Session;

/// <summary>
/// Per-user locations for state that isn't tied to one dump: settings.json, recents, generated
/// samples, fallback workspaces and the WebView2 profile, all under
/// %LOCALAPPDATA%\Sagaro\Verdict (Sagaro app standard §6). Only settings were carried over from
/// the pre-Sagaro %LOCALAPPDATA%\DumpDebugger, which is neither moved nor deleted.
/// </summary>
public static class AppPaths
{
    /// <summary>
    /// Test-only override for <see cref="SettingsRoot"/> and <see cref="DataRoot"/>, so screenshot
    /// and test runs never touch the user's own settings or data.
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

    public static string DataRoot { get; set; } = Override ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sagaro", "Verdict");

    public static string Ensure(string relative)
    {
        string path = Path.Combine(DataRoot, relative);
        Directory.CreateDirectory(path);
        return path;
    }
}
