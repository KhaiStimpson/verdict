using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

public sealed partial class HostRpcServer
{
    private const string PinsFile = "pins.json";

    /// <summary>Pins and notes live in the dump's workspace sidecar, so they come back when the dump is reopened and flow into the report.</summary>
    private IReadOnlyList<Pin> ListPins() => ReadPins(RequireWorkspace());

    private IReadOnlyList<Pin> UpsertPin(PinUpsert upsert)
    {
        Workspace workspace = RequireWorkspace();
        List<Pin> pins = ReadPins(workspace);
        int i = pins.FindIndex(p => p.Uri == EntityUri.Canonical(upsert.Uri));
        DateTimeOffset now = _clock.GetUtcNow();
        Pin pin = new(EntityUri.Canonical(upsert.Uri), upsert.Kind, upsert.Label, upsert.Note ?? (i >= 0 ? pins[i].Note : ""), i >= 0 ? pins[i].CreatedAt : now, now);
        if (i >= 0)
        {
            pins[i] = pin;
        }
        else
        {
            pins.Add(pin);
        }

        workspace.Write(PinsFile, pins);
        return pins;
    }

    private IReadOnlyList<Pin> RemovePin(string uri)
    {
        Workspace workspace = RequireWorkspace();
        List<Pin> pins = ReadPins(workspace);
        pins.RemoveAll(p => p.Uri == EntityUri.Canonical(uri));
        workspace.Write(PinsFile, pins);
        return pins;
    }

    /// <summary>Older versions could save a URI with <c>( ) ' ! *</c> unescaped, which then matched nothing.</summary>
    internal static List<Pin> ReadPins(Workspace workspace) =>
        (workspace.Read<List<Pin>>(PinsFile) ?? [])
            .Select(p => p with { Uri = EntityUri.Canonical(p.Uri) })
            .GroupBy(p => p.Uri)
            .Select(same => same.MaxBy(p => (p.Note.Length > 0, p.UpdatedAt))!)
            .ToList();

    private Workspace RequireWorkspace() =>
        _dump?.Workspace ?? throw new RpcException(new RpcError(RpcError.NoDumpOpen, "No dump is open."));
}
