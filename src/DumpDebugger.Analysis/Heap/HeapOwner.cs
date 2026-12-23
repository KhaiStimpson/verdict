using DumpDebugger.Analysis.Frames;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Analysis.Heap;

public static class HeapOwner
{
    /// <summary>"ProductRow.Description": the type and field of the object that references <paramref name="address"/> on its shortest root path.</summary>
    public static string? FieldHolding(ObjectExplorer explorer, ulong address)
    {
        RootPath? path = explorer.FindRoots(new RootsQuery(address, RootPathMode.Shortest), CancellationToken.None).Paths.FirstOrDefault();
        if (path is null)
        {
            return null;
        }

        if (path.Steps.Count >= 2 && path.Steps[^2] is { } owner && FrameClassifier.IsAppType(owner.TypeName, null))
        {
            string type = FrameClassifier.ShortTypeName(owner.TypeName);
            return owner.Via is { Length: > 0 } via && !via.StartsWith('[') ? $"{type}.{Locks.LockModelBuilder.CleanFieldName(via)}" : type;
        }

        return path.Root.Kind == RootKind.Static ? path.Root.Label.Replace("static ", "") : null;
    }
}
