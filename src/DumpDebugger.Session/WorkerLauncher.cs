using System.Diagnostics;
using DumpDebugger.Core.Dump;

namespace DumpDebugger.Session;

/// <summary>
/// Finds and launches the architecture-matching DumpDebugger.Worker (PLAN.md §2.2). Search
/// order: a <c>DUMPDEBUGGER_WORKER_WIN_X64</c>/<c>_X86</c> override, then
/// <c>Workers\win-{arch}\</c> next to the host (the shipped layout), then the worker's own
/// build output in a source checkout (so tests and <c>dotnet run</c> work without a copy step).
/// </summary>
public static class WorkerLauncher
{
    public static Process Launch(DumpArchitecture architecture, string pipeName)
    {
        string exePath = FindWorkerExecutable(architecture);
        ProcessStartInfo psi = new(exePath, pipeName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        return Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start worker: {exePath}");
    }

    public static string RidFor(DumpArchitecture architecture) => architecture switch
    {
        DumpArchitecture.X86 => "win-x86",
        DumpArchitecture.X64 => "win-x64",
        _ => throw new NotSupportedException(
            $"No worker for dump architecture '{architecture}'. x86 and x64 dumps are supported."),
    };

    public static string FindWorkerExecutable(DumpArchitecture architecture)
    {
        string rid = RidFor(architecture);
        string envName = $"DUMPDEBUGGER_WORKER_{rid.ToUpperInvariant().Replace('-', '_')}";
        string? envOverride = Environment.GetEnvironmentVariable(envName);
        if (envOverride is not null && File.Exists(envOverride))
        {
            return envOverride;
        }

        List<string> candidates = new()
        {
            Path.Combine(AppContext.BaseDirectory, "Workers", rid, "DumpDebugger.Worker.exe"),
        };

        string? repoSrc = FindAncestorWith(AppContext.BaseDirectory, "DumpDebugger.Worker");
        if (repoSrc is not null)
        {
            foreach (string config in new[] { "Debug", "Release" })
            {
                candidates.Add(Path.Combine(repoSrc, "DumpDebugger.Worker", "bin", config, "net10.0", rid, "DumpDebugger.Worker.exe"));
            }
        }

        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                $"Worker for {rid} not found. Looked in: {string.Join("; ", candidates)}. " +
                $"Build it with 'dotnet build src/DumpDebugger.Worker -r {rid}' or set {envName}.");
    }

    private static string? FindAncestorWith(string start, string childDirectory)
    {
        for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, childDirectory)))
            {
                return dir.FullName;
            }

            string src = Path.Combine(dir.FullName, "src");
            if (Directory.Exists(Path.Combine(src, childDirectory)))
            {
                return src;
            }
        }

        return null;
    }
}
