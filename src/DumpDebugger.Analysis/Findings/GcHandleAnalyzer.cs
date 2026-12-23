using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// GC handles: thousands of pinned objects (which the GC can't move, so the heap fragments
/// around them) or a strong-handle count that only grows (<c>GCHandle.Alloc</c> without
/// <c>Free</c>).
/// </summary>
public sealed class GcHandleAnalyzer : IFindingAnalyzer
{
    private const int MinPinned = 500;
    private const int WarnPinned = 1000;
    private const int MinStrong = 10_000;

    public string Name => "gc-handles";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        HeapIndex? index = context.Explorer?.Index;
        Dictionary<string, (int Count, long Bytes, ulong Sample)> pinned = new();
        Dictionary<string, (int Count, ulong Sample)> strong = new();
        int pinnedTotal = 0;
        long pinnedBytes = 0;
        int pinnedMovable = 0;
        int strongTotal = 0;
        foreach (ClrHandle handle in context.Runtime.EnumerateHandles())
        {
            ClrObject obj = handle.Object;
            if (!obj.IsValid || obj.Type?.Name is not { } typeName)
            {
                continue;
            }

            // Async-pinned handles are overlapped I/O in flight (one per pending socket or file
            // read): they scale with open connections and are released when the I/O completes.
            if (handle.HandleKind is ClrHandleKind.Pinned)
            {
                // The runtime pins a few object[] of its own (statics, the handle table): not the app's.
                if (typeName == "System.Object[]")
                {
                    continue;
                }

                long size = (long)obj.Size;
                pinnedTotal++;
                pinnedBytes += size;
                (int, long, ulong) current = pinned.GetValueOrDefault(typeName, (0, 0L, obj.Address));
                pinned[typeName] = (current.Item1 + 1, current.Item2 + size, current.Item3);

                // Pinning only hurts where the GC compacts: generations 0-2, not the large or pinned object heaps.
                if (index is not null && index.IndexOf(obj.Address) is var i and >= 0 && index.Generations[i] <= 2)
                {
                    pinnedMovable++;
                }
            }
            else if (handle.HandleKind == ClrHandleKind.Strong)
            {
                strongTotal++;
                (int, ulong) current = strong.GetValueOrDefault(typeName, (0, obj.Address));
                strong[typeName] = (current.Item1 + 1, current.Item2);
            }
        }

        if (pinnedTotal >= MinPinned)
        {
            KeyValuePair<string, (int Count, long Bytes, ulong Sample)> top = pinned.OrderByDescending(kv => kv.Value.Count).First();
            string? holder = context.Explorer is { } explorer ? StaticHolder(explorer, top.Value.Sample) : null;
            // Pinning only fragments the generations the GC compacts; on the large and pinned
            // object heaps it costs nothing, so only those pins can make this a warning.
            Severity severity = (index is null ? pinnedTotal : pinnedMovable) >= WarnPinned ? Severity.Warning : Severity.Info;
            string shortName = FrameClassifier.ShortTypeName(top.Key);
            yield return new AnalyzerResult(new Finding(
                "gc.pinned", Name, severity, Confidence.High,
                $"{Count(pinnedTotal)} objects are pinned, mostly {Code(shortName)}" + (holder is null ? "" : $" held by {Code(holder)}"),
                $"{Bytes(pinnedBytes)} pinned in total" + (index is null ? "" : $" · {Count(pinnedMovable)} of them in the compacting generations (0-2)"),
                "A pinned object can't be moved by the garbage collector. Thousands of them scattered through the ordinary heap stop the GC compacting around them, so free space is stranded between them and the process grows even though little is live. A pinning handle that is never freed also keeps its object alive forever.",
                [
                    holder is null
                        ? "Free every `GCHandle` you allocate (`handle.Free()` in a `finally` or in `Dispose`)."
                        : $"Free the handles created for {Code(holder)}: call `handle.Free()` in a `finally` or in `Dispose` when a buffer is returned.",
                    "For buffers that must stay pinned for a long time, allocate them on the Pinned Object Heap (`GC.AllocateArray<byte>(size, pinned: true)`), where pinning costs nothing.",
                    "For a short native call, pin with `fixed` or pass a `Span<T>` instead of holding a handle.",
                ],
                [Symptom.HighMemory],
                [
                    EntityUri.ObjectRef(top.Value.Sample, shortName, $"one of {Count(top.Value.Count)} pinned"),
                    EntityUri.TypeRef(top.Key, shortName, $"{Count(top.Value.Count)} pinned · {Bytes(top.Value.Bytes)}"),
                ],
                Scores.For(severity, Confidence.High, Math.Min(1, pinnedTotal / 10_000.0)),
                FindingVisual.Heap));
        }

        if (strongTotal >= MinStrong)
        {
            KeyValuePair<string, (int Count, ulong Sample)> top = strong.OrderByDescending(kv => kv.Value.Count).First();
            string shortName = FrameClassifier.ShortTypeName(top.Key);
            yield return new AnalyzerResult(new Finding(
                "gc.strong-handles", Name, Severity.Warning, Confidence.Medium,
                $"{Count(strongTotal)} strong GC handles are open, mostly on {Code(shortName)}",
                $"{Count(top.Value.Count)} × {shortName}",
                "A strong GC handle keeps its object alive until the handle is freed, whatever else stops referencing it. A count this high usually means `GCHandle.Alloc` (often for a callback or state passed to native code) without a matching `Free`.",
                [
                    "Find where the handles are allocated and free each one when the native side is done with it.",
                    $"Open {Chip(EntityUri.Object(top.Value.Sample))}: its GC-root path shows the handle as the root.",
                    "Prefer `SafeHandle`, or a single long-lived handle to a dispatcher object, over one handle per item.",
                ],
                [Symptom.HighMemory],
                [
                    EntityUri.ObjectRef(top.Value.Sample, shortName, $"one of {Count(top.Value.Count)}"),
                    EntityUri.TypeRef(top.Key, shortName, $"{Count(top.Value.Count)} strong handles"),
                ],
                Scores.For(Severity.Warning, Confidence.Medium, Math.Min(1, strongTotal / 100_000.0))));
        }
    }

    /// <summary>The static field one of the object's root paths starts from (the handle itself is always a root, so look past it).</summary>
    private static string? StaticHolder(ObjectExplorer explorer, ulong address) =>
        explorer.FindRoots(new RootsQuery(address, RootPathMode.All, 8), CancellationToken.None).Paths
            .FirstOrDefault(p => p.Root.Kind == RootKind.Static)?.Root.Label.Replace("static ", "");
}
