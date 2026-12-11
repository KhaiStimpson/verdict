using System.Runtime.CompilerServices;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>
/// Keeps every test away from the user's own settings.json: stores created without a path
/// (SettingsStore.Default) write under a temp folder, with no pre-Sagaro files to migrate.
/// </summary>
internal static class TestSettingsRoot
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var root = Path.Combine(Path.GetTempPath(), $"verdict-tests-{Environment.ProcessId}");
        AppPaths.SettingsRoot = Path.Combine(root, "settings");
        AppPaths.LegacyRoot = Path.Combine(root, "legacy");
    }
}
