using System.Text.Json;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Session;

/// <summary>
/// The pins and notes of one dump. They are saved in the workspace's folder, but earlier openings may
/// have saved some in one of <see cref="Workspace.OtherFolders"/>, so reading puts them all together.
/// The other folders are never changed. Editing or removing a pin that also has a copy in one of them
/// is recorded in <see cref="SupersededFile"/>, so the old copy doesn't come back.
/// </summary>
internal static class PinStore
{
    public const string PinsFile = "pins.json";

    /// <summary>By pin URI: copies last changed at or before this time have been edited or removed since.</summary>
    public const string SupersededFile = "pins.superseded.json";

    public static List<Pin> Read(Workspace workspace) => Load(workspace).Pins;

    /// <summary>The pins files that are there but can't be read, so what's in them isn't listed.</summary>
    public static IReadOnlyList<string> Unreadable(Workspace workspace) =>
        new[] { workspace.Directory }.Concat(workspace.OtherFolders)
            .Where(folder => !TryRead(folder, out _, out _))
            .Select(folder => Path.Combine(folder, PinsFile))
            .ToList();

    public static List<Pin> Upsert(Workspace workspace, PinUpsert upsert, DateTimeOffset now)
    {
        Loaded loaded = Load(workspace);
        List<Pin> pins = loaded.Pins;
        string uri = EntityUri.Canonical(upsert.Uri);
        int i = pins.FindIndex(p => p.Uri == uri);
        DateTimeOffset updated = loaded.Supersede(uri) is { } old && now <= old ? old.AddTicks(1) : now;
        Pin pin = new(uri, upsert.Kind, upsert.Label, upsert.Note ?? (i >= 0 ? pins[i].Note : ""), i >= 0 ? pins[i].CreatedAt : now, updated);
        if (i >= 0)
        {
            pins[i] = pin;
        }
        else
        {
            pins.Add(pin);
        }

        Save(workspace, loaded);
        return pins;
    }

    public static List<Pin> Remove(Workspace workspace, string uri)
    {
        Loaded loaded = Load(workspace);
        string canonical = EntityUri.Canonical(uri);
        loaded.Supersede(canonical);
        loaded.Pins.RemoveAll(p => p.Uri == canonical);
        Save(workspace, loaded);
        return loaded.Pins;
    }

    /// <summary>Pins first: if the second write fails, an old copy shows again, but nothing is lost.</summary>
    private static void Save(Workspace workspace, Loaded loaded)
    {
        workspace.Write(PinsFile, loaded.Pins);
        if (loaded.SupersededChanged)
        {
            workspace.Write(SupersededFile, loaded.Superseded);
        }
    }

    /// <summary>Throws when the workspace's own pins can't be read, so that a change never replaces them.</summary>
    private static Loaded Load(Workspace workspace)
    {
        List<Pin> own = workspace.Read<List<Pin>>(PinsFile) ?? [];
        Dictionary<string, DateTimeOffset> superseded = workspace.Read<Dictionary<string, DateTimeOffset>>(SupersededFile) ?? [];
        List<Pin> elsewhere = [];
        foreach (string folder in workspace.OtherFolders)
        {
            if (TryRead(folder, out List<Pin> pins, out Dictionary<string, DateTimeOffset> older))
            {
                elsewhere.AddRange(pins.Select(Canonical));
                foreach ((string uri, DateTimeOffset through) in older)
                {
                    superseded[uri] = superseded.TryGetValue(uri, out DateTimeOffset known) && known > through ? known : through;
                }
            }
        }

        List<Pin> merged = own.Select(Canonical).Concat(elsewhere)
            .Where(p => !superseded.TryGetValue(p.Uri, out DateTimeOffset through) || p.UpdatedAt > through)
            .GroupBy(p => p.Uri)
            .Select(Merge)
            .ToList();
        return new Loaded(merged, elsewhere, superseded);
    }

    /// <summary>Older versions could save a URI with <c>( ) ' ! *</c> unescaped, which then matched nothing.</summary>
    private static Pin Canonical(Pin pin) => pin with { Uri = EntityUri.Canonical(pin.Uri) };

    /// <summary>One pin from its copies: the newest that has a note, with any other note the copies hold below it.</summary>
    private static Pin Merge(IEnumerable<Pin> copies)
    {
        List<Pin> newestFirst = copies.OrderByDescending(p => (p.Note.Length > 0, p.UpdatedAt)).ToList();
        string note = newestFirst[0].Note;
        foreach (Pin copy in newestFirst)
        {
            if (!note.Contains(copy.Note, StringComparison.Ordinal))
            {
                note += "\n\n" + copy.Note;
            }
        }

        return newestFirst[0] with { Note = note };
    }

    private static bool TryRead(string folder, out List<Pin> pins, out Dictionary<string, DateTimeOffset> superseded)
    {
        pins = [];
        superseded = [];
        try
        {
            pins = Workspace.ReadFrom<List<Pin>>(folder, PinsFile) ?? [];
            superseded = Workspace.ReadFrom<Dictionary<string, DateTimeOffset>>(folder, SupersededFile) ?? [];
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private sealed record Loaded(List<Pin> Pins, List<Pin> Elsewhere, Dictionary<string, DateTimeOffset> Superseded)
    {
        public bool SupersededChanged { get; private set; }

        /// <summary>Marks the other folders' copies of a pin as out of date. Returns when the newest was changed, or null without copies.</summary>
        public DateTimeOffset? Supersede(string uri)
        {
            List<DateTimeOffset> copies = Elsewhere.Where(p => p.Uri == uri).Select(p => p.UpdatedAt).ToList();
            if (copies.Count == 0)
            {
                return null;
            }

            DateTimeOffset newest = copies.Max();
            if (!Superseded.TryGetValue(uri, out DateTimeOffset known) || known < newest)
            {
                Superseded[uri] = newest;
                SupersededChanged = true;
            }

            return newest;
        }
    }
}
