using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>Recently opened dumps with their last verdict badge, in %LOCALAPPDATA%\Sagaro\Verdict\recents.json.</summary>
/// <param name="filePath">The list's file; the per-user one when null (tests point it elsewhere).</param>
/// <param name="clock">When a dump counts as opened; the system clock when null.</param>
public sealed class RecentsStore(string? filePath = null, TimeProvider? clock = null)
{
    private const int Max = 20;
    private const int Attempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>One read or change at a time, in the order they were asked for.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string FilePath => filePath ?? Path.Combine(AppPaths.Ensure(""), "recents.json");

    /// <summary>The list, or an empty one when it can't be read even after a short wait.</summary>
    public async Task<IReadOnlyList<RecentDump>> ListAsync()
    {
        try
        {
            List<RecentDump> items = await WhenFreeAsync(Load).ConfigureAwait(false);
            return items.Select(r => r with { Exists = File.Exists(r.Path) }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public Task TouchAsync(DumpMetadata metadata, Diagnosis? diagnosis) => ChangeAsync(items =>
    {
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
        return true;
    });

    public Task UpdateVerdictAsync(string path, Diagnosis diagnosis) => ChangeAsync(items =>
    {
        int i = items.FindIndex(r => DumpSession.SamePath(r.Path, path));
        if (i < 0)
        {
            return false;
        }

        (Severity severity, string label) = Badge(diagnosis);
        items[i] = items[i] with { VerdictSeverity = severity, VerdictLabel = label };
        return true;
    });

    public Task RemoveAsync(string path) => ChangeAsync(items => items.RemoveAll(r => DumpSession.SamePath(r.Path, path)) > 0);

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

    /// <summary>Reads, changes and writes the list. Throws, leaving the file alone, when it can't be read.</summary>
    /// <param name="change">Returns whether there is anything to save.</param>
    private Task ChangeAsync(Func<List<RecentDump>, bool> change) => WhenFreeAsync(() =>
    {
        List<RecentDump> items = Load();
        if (change(items))
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(items.Take(Max), ContractJson.Indented));
        }

        return true;
    });

    /// <summary>Waits briefly while another program holds the file open. The last attempt throws.</summary>
    private static async Task<T> WhenFreeAsync<T>(Func<T> action)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return action();
                }
                catch (Exception ex) when (attempt < Attempts && ex is (IOException or UnauthorizedAccessException))
                {
                    await Task.Delay(RetryDelay).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// The saved list. One that can't be read right now throws instead of reading as empty, because
    /// callers write the result back. A damaged file does read as empty.
    /// </summary>
    private List<RecentDump> Load()
    {
        try
        {
            List<RecentDump?> items = ContractJson.Deserialize<List<RecentDump?>>(File.ReadAllText(FilePath)) ?? [];
            return items.OfType<RecentDump>().Where(r => !string.IsNullOrWhiteSpace(r.Path)).ToList();
        }
        catch (Exception ex) when (ex is JsonException or FileNotFoundException)
        {
            return [];
        }
    }
}
