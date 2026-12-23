using System.Runtime.CompilerServices;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>
/// Keeps every test away from the user's own settings and data: the test-only data root
/// variable points this process (and the workers it starts, which inherit it) at a temp folder,
/// and there are no pre-Sagaro files to migrate.
/// </summary>
internal static class TestSettingsRoot
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        string root = Path.Combine(Path.GetTempPath(), $"verdict-tests-{Environment.ProcessId}");
        Environment.SetEnvironmentVariable(AppPaths.RootOverrideVariable, root);
        AppPaths.SettingsRoot = root;
        AppPaths.DataRoot = root;
        AppPaths.LegacyRoot = Path.Combine(root, "legacy");
    }
}
