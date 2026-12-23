using System.Collections.Concurrent;
using System.Diagnostics;

namespace DumpDebugger.Tests;

/// <summary>
/// Real dumps produced by DumpDebugger.DumpGen. Dumps aren't committed (they're large and
/// machine-specific), so a missing fixture is generated on first use into fixtures/ and
/// reused afterwards. Delete fixtures/&lt;scenario&gt;.dmp to force a fresh capture.
/// </summary>
internal static class FixtureDumps
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Pending = new();

    // Different scenarios can start concurrently. Share one build so they never race to
    // write the same DLL, and skip MSBuild entirely when no captures are needed.
    private static readonly string Project = Repo.Path("src", "DumpDebugger.DumpGen");
    private static readonly Lazy<Task<string>> Generator = new(BuildGeneratorAsync);

    public static Task<string> GetAsync(string scenario) =>
        Pending.GetOrAdd(scenario, s => new Lazy<Task<string>>(() => EnsureAsync(s))).Value;

    private static async Task<string> EnsureAsync(string scenario)
    {
        string path = Repo.Path("fixtures", $"{scenario}.dmp");
        if (File.Exists(path))
        {
            return path;
        }

        await GenerateAsync(scenario, path);
        return path;
    }

    /// <summary>
    /// Captures <paramref name="scenario"/> into <paramref name="path"/> now, from the current
    /// DumpGen build. Tests about PDBs use this rather than a kept fixture: a fixture outlives
    /// the build it was captured from, and its PDB with it.
    /// </summary>
    public static async Task GenerateAsync(string scenario, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string generator = await Generator.Value;
        ProcessStartInfo capture = new(generator)
        {
            WorkingDirectory = Project,
            ArgumentList = { path, "--scenario", scenario },
        };
        await RunAsync(capture, $"DumpGen for '{scenario}'", path);
    }

    private static async Task<string> BuildGeneratorAsync()
    {
        // Keep the Debug frames used by the golden and source-line tests, even for Release tests.
        // Launch the apphost: DumpGen uses Environment.ProcessPath to start its victim.
        string appHost = OperatingSystem.IsWindows() ? "DumpDebugger.DumpGen.exe" : "DumpDebugger.DumpGen";
        string generator = Path.Combine(Project, "bin", "Debug", "net10.0", appHost);
        await RunAsync(new ProcessStartInfo("dotnet") { ArgumentList = { "build", Project, "-c", "Debug" } },
            "DumpGen build", generator);
        return generator;
    }

    private static async Task RunAsync(ProcessStartInfo psi, string operation, string expectedFile)
    {
        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using Process process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !File.Exists(expectedFile))
        {
            throw new InvalidOperationException($"{operation} failed (exit {process.ExitCode}, expected '{expectedFile}'): {await stdout}\n{await stderr}");
        }
    }
}

/// <summary>Tests that open fixtures through the bridge write to (and some reset) the fixture's workspace sidecar.</summary>
[CollectionDefinition(Name)]
public sealed class WorkspaceCollection
{
    public const string Name = "fixture workspaces";
}
