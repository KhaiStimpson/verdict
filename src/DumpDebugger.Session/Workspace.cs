using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>
/// The sidecar folder for one dump (PLAN.md §3.1): <c>&lt;dump&gt;.verdict/</c> next to the
/// .dmp, or under %LOCALAPPDATA% when that folder can't be written to. It caches the
/// diagnosis (so reopening is instant) and, from R6/R7, pins, notes and the heap snapshot.
/// Cached analysis is only reused when the dump file, the analysis engine and the loaded runtimes are unchanged.
/// </summary>
public sealed class Workspace
{
    private const string ManifestFile = "workspace.json";
    private const string DiagnosisFile = "diagnosis.json";

    /// <summary>The sidecar folder's suffix: <c>deadlock.dmp.verdict</c>.</summary>
    public const string SidecarExtension = ".verdict";

    /// <summary>Deprecated alias: the pre-Sagaro suffix, still used when it already exists.</summary>
    public const string LegacySidecarExtension = ".dumpdebugger"; // Deprecated alias (pre-Sagaro)

    private Workspace(string dumpPath, string directory, string[] otherFolders, string? unwritableFolder = null)
    {
        DumpPath = dumpPath;
        Directory = directory;
        OtherFolders = otherFolders;
        UnwritableFolder = unwritableFolder;
    }

    public string DumpPath { get; }

    /// <summary>The one folder this opening writes to.</summary>
    public string Directory { get; }

    /// <summary>
    /// Where other openings of this dump may have saved something. They are only ever read, and usually
    /// don't exist.
    /// </summary>
    public IReadOnlyList<string> OtherFolders { get; }

    /// <summary>The dump's own folder when it can't be written to and <see cref="Directory"/> is the per-user one; otherwise null.</summary>
    public string? UnwritableFolder { get; }

    /// <summary>
    /// Picks the folder to write to: the dump's own one, which is the new-style one unless only the old
    /// one (<see cref="LegacySidecarExtension"/>) exists, or the per-user one when that can't be written to.
    /// An old folder that can't be written to never leads to a new one beside it, which would win from then on.
    /// </summary>
    public static Workspace For(string dumpPath)
    {
        string full = Path.GetFullPath(dumpPath);
        string beside = full + SidecarExtension;

        // Deprecated alias: .dumpdebugger (pre-Sagaro). A dump that already has the old sidecar
        // keeps using it, unmoved, so its cached analysis, pins and notes stay with it.
        string legacy = full + LegacySidecarExtension;
        string own = !System.IO.Directory.Exists(beside) && System.IO.Directory.Exists(legacy) ? legacy : beside;

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..16];
        string fallback = Path.Combine(AppPaths.DataRoot, "Workspaces", $"{Path.GetFileName(full)}-{hash}");

        bool writable = TryEnsureWritable(own);
        string chosen = writable ? own : fallback;
        System.IO.Directory.CreateDirectory(chosen);
        string[] others = new[] { beside, legacy, fallback }.Where(folder => folder != chosen).ToArray();
        return new Workspace(full, chosen, others, writable ? null : own);
    }

    public string PathOf(string file) => Path.Combine(Directory, file);

    /// <summary>
    /// The cached diagnosis, valid only for the same dump file, engine and runtime identity
    /// (<see cref="DumpMetadataExtensions.RuntimeIdentity"/>): a newly loadable runtime or a
    /// different primary runtime means the cached result describes other data.
    /// </summary>
    public Diagnosis? TryLoadDiagnosis(string runtimeIdentity)
    {
        try
        {
            if (Read<WorkspaceManifest>(ManifestFile) != CurrentManifest(runtimeIdentity))
            {
                return null;
            }

            Diagnosis? diagnosis = Read<Diagnosis>(DiagnosisFile);
            return diagnosis is { SchemaVersion: Diagnosis.CurrentSchemaVersion, Complete: true } ? diagnosis : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null; // corrupt or stale cache: recompute
        }
    }

    public void SaveDiagnosis(Diagnosis diagnosis, string runtimeIdentity)
    {
        Write(DiagnosisFile, diagnosis with { FromCache = false });
        Write(ManifestFile, CurrentManifest(runtimeIdentity));
    }

    private const string SnapshotFile = "snapshot.json";
    private const string SnapshotManifestFile = "snapshot.manifest.json";

    /// <summary>
    /// The compare snapshot, valid for the same dump file and engine as when it was built, and,
    /// when <paramref name="runtimeIdentity"/> is given, the same runtime identity. Compare
    /// candidates other than the open dump pass null: their snapshot only has to be self-consistent.
    /// </summary>
    public HeapSnapshot? TryLoadSnapshot(string? runtimeIdentity = null)
    {
        try
        {
            WorkspaceManifest? manifest = Read<WorkspaceManifest>(SnapshotManifestFile);
            if (manifest is null || manifest != CurrentManifest(runtimeIdentity ?? manifest.RuntimeIdentity))
            {
                return null;
            }

            return Read<HeapSnapshot>(SnapshotFile) is { SchemaVersion: HeapSnapshot.CurrentSchemaVersion } s ? s : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public bool HasSnapshot => HasSnapshotFor(null);

    public bool HasSnapshotFor(string? runtimeIdentity) => File.Exists(PathOf(SnapshotFile)) && TryLoadSnapshot(runtimeIdentity) is not null;

    public void SaveSnapshot(HeapSnapshot snapshot, string runtimeIdentity)
    {
        Write(SnapshotFile, snapshot);
        Write(SnapshotManifestFile, CurrentManifest(runtimeIdentity));
    }

    public T? Read<T>(string file) => ReadFrom<T>(Directory, file);

    /// <summary>Null when the file isn't there. A file that is there but can't be read throws, so it never passes for a missing one.</summary>
    internal static T? ReadFrom<T>(string folder, string file)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(folder, file)), ContractJson.Options);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return default;
        }
    }

    public void Write<T>(string file, T value)
    {
        AtomicFile.WriteAllText(PathOf(file), JsonSerializer.Serialize(value, ContractJson.Indented));
    }

    private WorkspaceManifest CurrentManifest(string? runtimeIdentity)
    {
        FileInfo info = new(DumpPath);
        return new WorkspaceManifest(Engine.Version, info.Length, info.LastWriteTimeUtc.Ticks, runtimeIdentity);
    }

    /// <summary>The test file's name is unique, so two openings at the same moment don't fail each other's test.</summary>
    private static bool TryEnsureWritable(string directory)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
            using FileStream stream = new(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record WorkspaceManifest(string EngineVersion, long DumpSize, long DumpWriteTicks, string? RuntimeIdentity);
}
