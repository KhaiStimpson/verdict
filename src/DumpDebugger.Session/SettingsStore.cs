using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Session;

/// <summary>
/// The app's one settings file, <c>%LOCALAPPDATA%\Sagaro\Verdict\settings.json</c> (Sagaro app
/// standard §6): the common keys (Theme, ReducedMotion, InspectorWidth) plus the app's own
/// sections (Mcp, Symbols), all in PascalCase. Sections are kept as JSON objects so each store
/// (MCP, symbols) owns its own shape. Every write is a read-modify-write of the whole file under
/// one lock, so the stores never overwrite each other's sections.
/// </summary>
/// <remarks>
/// On first run, when the file is missing, the pre-Sagaro <c>mcp.json</c> and
/// <c>symbols.json</c> are read once into it and left where they are. The theme lived in the old
/// WebView2 profile's localStorage, which only the page can read, so it is migrated by the page
/// (see <see cref="AppSettings.ThemeMigrated"/>).
/// </remarks>
public sealed class SettingsStore
{
    public const int DefaultInspectorWidth = 360;
    public const int MinInspectorWidth = 300;

    private const int ReadAttempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    private static readonly object Gate = new();

    /// <summary>Holds changes in the order they were asked for while one waits for a busy file.</summary>
    private static readonly SemaphoreSlim Changes = new(1, 1);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly string? _legacyRoot;

    /// <param name="filePath">The settings file; the per-user one when null (tests point it elsewhere).</param>
    /// <param name="legacyRoot">Where the pre-Sagaro mcp.json and symbols.json live; the old per-user folder when null.</param>
    public SettingsStore(string? filePath = null, string? legacyRoot = null)
    {
        _path = filePath ?? Path.Combine(AppPaths.SettingsRoot, "settings.json");
        _legacyRoot = legacyRoot ?? (filePath is null ? AppPaths.LegacyRoot : null);
    }

    /// <summary>One store per process for the default file, shared by the host, MCP and symbol stores.</summary>
    public static SettingsStore Default { get; } = new();

    public string FilePath => _path;

    public AppSettings Load()
    {
        JsonObject root = ReadRoot();
        return new AppSettings(
            Enum<ThemePreference>(root["Theme"], ThemePreference.System),
            Enum<ReducedMotionPreference>(root["ReducedMotion"], ReducedMotionPreference.System),
            Width(root["InspectorWidth"]),
            root["ThemeMigrated"]?.GetValueKind() == JsonValueKind.True);
    }

    /// <summary>Applies the non-null fields of <paramref name="patch"/> and returns the result.</summary>
    public async Task<AppSettings> UpdateAsync(SettingsPatch patch)
    {
        await ChangeAsync(root =>
        {
            if (patch.Theme is { } theme)
            {
                root["Theme"] = theme.ToString();
            }

            if (patch.ReducedMotion is { } motion)
            {
                root["ReducedMotion"] = motion.ToString();
            }

            if (patch.InspectorWidth is { } width)
            {
                root["InspectorWidth"] = ClampWidth(width);
            }

            if (patch.ThemeMigrated is { } migrated)
            {
                root["ThemeMigrated"] = migrated;
            }
        }).ConfigureAwait(false);

        return Load();
    }

    /// <summary>An app-specific section (Mcp, Symbols), or null when it isn't there or can't be read.</summary>
    public T? ReadSection<T>(string name)
        where T : class
    {
        try
        {
            return ReadRoot()[name]?.Deserialize<T>(Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task WriteSectionAsync<T>(string name, T value)
    {
        JsonNode? section = JsonSerializer.SerializeToNode(value, Json);
        return ChangeAsync(root => root[name] = section);
    }

    /// <summary>
    /// <see cref="WriteSectionAsync"/> without the wait: throws at once when another program holds
    /// the file open. For startup, which can't await.
    /// </summary>
    public void WriteSection<T>(string name, T value)
    {
        JsonNode? section = JsonSerializer.SerializeToNode(value, Json);
        TryChange(root => root[name] = section, lastAttempt: true);
    }

    /// <summary>Reads, changes and writes the file, waiting briefly while another program holds it open.</summary>
    private async Task ChangeAsync(Action<JsonObject> change)
    {
        await Changes.WaitAsync().ConfigureAwait(false);
        try
        {
            for (int attempt = 1; !TryChange(change, lastAttempt: attempt == ReadAttempts); attempt++)
            {
                await Task.Delay(RetryDelay).ConfigureAwait(false);
            }
        }
        finally
        {
            Changes.Release();
        }
    }

    /// <returns>False when the file couldn't be read right now. The last attempt throws instead.</returns>
    private bool TryChange(Action<JsonObject> change, bool lastAttempt)
    {
        lock (Gate)
        {
            JsonObject root;
            try
            {
                root = ReadRoot(toChange: true);
            }
            catch (IOException) when (!lastAttempt)
            {
                return false;
            }

            change(root);
            WriteRoot(root);
            return true;
        }
    }

    /// <summary>Any JSON number will do: people edit this file, and 360.5 must not stop the app starting.</summary>
    private static int Width(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.Number && double.TryParse(node.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out double width)
            ? ClampWidth((int)Math.Clamp(width, 0, int.MaxValue))
            : DefaultInspectorWidth;

    private static int ClampWidth(int width) => Math.Max(MinInspectorWidth, Math.Min(width, 4000));

    private static T Enum<T>(JsonNode? node, T fallback)
        where T : struct, System.Enum =>
        node?.GetValueKind() == JsonValueKind.String && System.Enum.TryParse<T>(node.GetValue<string>(), ignoreCase: true, out T value)
            ? value
            : fallback;

    /// <param name="toChange">
    /// The caller writes the result back, so a file another program holds open must not read as
    /// empty: fail and leave it alone. Damaged JSON is still replaced.
    /// </param>
    private JsonObject ReadRoot(bool toChange = false)
    {
        lock (Gate)
        {
            if (!File.Exists(_path))
            {
                JsonObject fresh = Migrate();
                WriteRoot(fresh);
                return fresh;
            }

            try
            {
                return JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? Defaults();
            }
            catch (Exception ex) when (ex is JsonException || (!toChange && ex is IOException or UnauthorizedAccessException))
            {
                // Unreadable settings: carry on with the defaults.
                return Defaults();
            }
        }
    }

    private void WriteRoot(JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, root.ToJsonString(Json));
    }

    private static JsonObject Defaults() => new()
    {
        ["Theme"] = nameof(ThemePreference.System),
        ["ReducedMotion"] = nameof(ReducedMotionPreference.System),
        ["InspectorWidth"] = DefaultInspectorWidth,
    };

    /// <summary>First run: the defaults plus whatever the pre-Sagaro mcp.json and symbols.json held.</summary>
    private JsonObject Migrate()
    {
        JsonObject root = Defaults();
        if (_legacyRoot is null)
        {
            return root;
        }

        // Deprecated: pre-Sagaro location, read once for settings migration.
        if (ReadLegacy(Path.Combine(_legacyRoot, "mcp.json")) is { } mcp)
        {
            root["Mcp"] = mcp;
        }

        if (ReadLegacy(Path.Combine(_legacyRoot, "symbols.json")) is { } symbols)
        {
            root["Symbols"] = symbols;
        }

        return root;
    }

    /// <summary>An old camelCase settings file as a PascalCase object, or null when it's missing or unreadable.</summary>
    private static JsonObject? ReadLegacy(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject old ? Pascal(old) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static JsonObject Pascal(JsonObject source)
    {
        JsonObject result = new();
        foreach ((string key, JsonNode? value) in source)
        {
            string name = key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..];
            result[name] = value is JsonObject inner ? Pascal(inner) : value?.DeepClone();
        }

        return result;
    }
}
