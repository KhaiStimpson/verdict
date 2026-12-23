using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>
/// The <c>Symbols</c> section of settings.json (<see cref="SettingsStore"/>): the folders searched
/// for the app's PDBs and source files. Read each time a dump is opened, so dumps an agent opens
/// through the MCP server use the same folders as the one on screen.
/// </summary>
/// <param name="filePath">The settings file; the per-user one when null (tests point it elsewhere).</param>
public sealed class SymbolSettingsStore(string? filePath = null)
{
    public const int MaxPaths = 32;
    public const string Section = "Symbols";

    private readonly SettingsStore _settings = filePath is null ? SettingsStore.Default : new SettingsStore(filePath);

    public SymbolSettings Load() =>
        _settings.ReadSection<SymbolSettings>(Section) is { } stored ? Normalize(stored) : new SymbolSettings([], []);

    public async Task<SymbolSettings> SaveAsync(SymbolSettings settings)
    {
        SymbolSettings clean = Normalize(settings);
        await _settings.WriteSectionAsync(Section, clean).ConfigureAwait(false);
        return clean;
    }

    /// <summary>Trimmed, absolute, de-duplicated folders in the order given. Relative paths are dropped: they would mean something different in the worker.</summary>
    public static SymbolSettings Normalize(SymbolSettings settings) =>
        new(Clean(settings.SymbolPaths), Clean(settings.SourcePaths));

    private static List<string> Clean(IReadOnlyList<string>? paths) =>
        (paths ?? [])
            .Select(p => (p ?? "").Trim().Trim('"'))
            .Where(p => p.Length > 0 && IsAbsolute(p))
            .Select(p => p.Length > 3 ? p.TrimEnd('\\', '/') : p)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxPaths)
            .ToList();

    private static bool IsAbsolute(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
