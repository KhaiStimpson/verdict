using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;

namespace DumpDebugger.Session;

/// <summary>Recently opened dumps with their last verdict badge, in %LOCALAPPDATA%\Sagaro\Verdict\recents.json.</summary>
/// <param name="filePath">The list's file; the per-user one when null (tests point it elsewhere).</param>
/// <param name="clock">When a dump counts as opened; the system clock when null.</param>
public sealed class RecentsStore(string? filePath = null, TimeProvider? clock = null)
{
    private const int Max = 20;
    private readonly object _lock = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string FilePath => filePath ?? Path.Combine(AppPaths.Ensure(""), "recents.json");

    public IReadOnlyList<RecentDump> List()
    {
        lock (_lock)
        {
            return Load().Select(r => r with { Exists = File.Exists(r.Path) }).ToList();
        }
    }

    public void Touch(DumpMetadata metadata, Diagnosis? diagnosis)
    {
        lock (_lock)
        {
            List<RecentDump> items = Load();
            RecentDump? existing = items.FirstOrDefault(r => DumpSession.SamePath(r.Path, metadata.DumpPath));
            items.RemoveAll(r => DumpSession.SamePath(r.Path, metadata.DumpPath));
            RuntimeInfo? rt = metadata.PrimaryRuntime();
            (Severity? VerdictSeverity, string? VerdictLabel) badge = diagnosis is not null ? Badge(diagnosis) : (existing?.VerdictSeverity, existing?.VerdictLabel);
            items.Insert(0, new RecentDump(
                Path.GetFullPath(metadata.DumpPath),
                Path.GetFileName(metadata.DumpPath),
                Path.GetDirectoryName(Path.GetFullPath(metadata.DumpPath)) ?? "",
                _clock.GetUtcNow(),
                rt is null ? null : $"{(rt.Family == RuntimeFamily.NetFramework ? ".NET Fx" : ".NET")} {ShortVersion(rt.ProductVersion)}",
                metadata.Architecture.ToString().ToLowerInvariant(),
                metadata.FileSizeBytes,
                badge.VerdictSeverity,
                badge.VerdictLabel,
                true,
                IsSample(metadata.DumpPath)));
            Save(items.Take(Max).ToList());
        }
    }

    public void UpdateVerdict(string path, Diagnosis diagnosis)
    {
        lock (_lock)
        {
            List<RecentDump> items = Load();
            int i = items.FindIndex(r => DumpSession.SamePath(r.Path, path));
            if (i >= 0)
            {
                (Severity severity, string label) = Badge(diagnosis);
                items[i] = items[i] with { VerdictSeverity = severity, VerdictLabel = label };
                Save(items);
            }
        }
    }

    public void Remove(string path)
    {
        lock (_lock)
        {
            List<RecentDump> items = Load();
            items.RemoveAll(r => DumpSession.SamePath(r.Path, path));
            Save(items);
        }
    }

    /// <summary>The short badge on Home: "Deadlock", "Heap 3.1 GB", "Healthy".</summary>
    public static (Severity, string) Badge(Diagnosis d)
    {
        Finding? top = d.Findings.FirstOrDefault();
        if (top is null)
        {
            return (Severity.Ok, "Healthy");
        }

        // Nothing urgent, but a memory note is still what someone would want to see in the list.
        if (d.Verdict.Severity == Severity.Ok)
        {
            return top.Analyzer == "heap-dominance" ? (Severity.Info, "Heap " + (d.Vitals.FirstOrDefault(v => v.Key == "heap")?.Value ?? "")) : (Severity.Ok, "Healthy");
        }

        string label = top.Analyzer switch
        {
            "deadlock" => "Deadlock",
            "lock-contention" => "Lock convoy",
            "threadpool-starvation" => "Thread-pool starvation",
            "sync-over-async" => "Sync-over-async",
            "exceptions" => "Exceptions",
            "finalizer" => "Finalizer backlog",
            "loh-fragmentation" => "LOH fragmentation",
            "http-sockets" => "Socket exhaustion",
            "timers" => "Timer leak",
            "heap-dominance" => "Heap " + (d.Vitals.FirstOrDefault(v => v.Key == "heap")?.Value ?? ""),
            _ => top.Title.Replace("`", "") is { Length: > 28 } t ? t[..27] + "…" : top.Title.Replace("`", ""),
        };
        return (top.Severity, label.Trim());
    }

    private static string ShortVersion(string v)
    {
        string[] parts = v.Split('.');
        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : v;
    }

    private static bool IsSample(string path) =>
        Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "").Equals("Samples", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).StartsWith("sample-", StringComparison.OrdinalIgnoreCase);

    private List<RecentDump> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? Core.Rpc.ContractJson.Deserialize<List<RecentDump>>(File.ReadAllText(FilePath)) ?? []
                : [];
        }
        catch
        {
            return [];
        }
    }

    private void Save(List<RecentDump> items) =>
        AtomicFile.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(items, Core.Rpc.ContractJson.Indented));
}
