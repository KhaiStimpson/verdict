using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

public sealed partial class HostRpcServer
{
    /// <summary>Pins and notes live in the dump's workspace sidecar, so they come back when the dump is reopened and flow into the report.</summary>
    private IReadOnlyList<Pin> ListPins() => PinStore.Read(RequireWorkspace());

    private IReadOnlyList<Pin> UpsertPin(PinUpsert upsert) => PinStore.Upsert(RequireWorkspace(), upsert, _clock.GetUtcNow());

    private IReadOnlyList<Pin> RemovePin(string uri) => PinStore.Remove(RequireWorkspace(), uri);

    /// <summary>What to tell the user when the dump's own folder can't hold its workspace, or saved pins can't be read.</summary>
    internal static string? WorkspaceNotice(Workspace workspace)
    {
        List<string> parts = PinStore.Unreadable(workspace)
            .Select(file => $"Couldn't read {file}, so the pins and notes in it aren't shown.")
            .ToList();
        if (workspace.UnwritableFolder is { } folder)
        {
            parts.Insert(0, $"Couldn't save to {folder}. The analysis, pins and notes for this dump are saved in {workspace.Directory} instead.");
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private Workspace RequireWorkspace() =>
        _dump?.Workspace ?? throw new RpcException(new RpcError(RpcError.NoDumpOpen, "No dump is open."));
}
