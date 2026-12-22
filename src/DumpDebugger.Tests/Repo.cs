namespace DumpDebugger.Tests;

/// <summary>Paths inside the source checkout the tests run from.</summary>
internal static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    /// <summary>Time limits hold on a developer's machine; a shared CI runner gets room for its noise.</summary>
    public static TimeSpan Within(int seconds) =>
        TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("CI") is null ? seconds : seconds * 10);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "DumpDebugger.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (DumpDebugger.slnx).");
    }
}
