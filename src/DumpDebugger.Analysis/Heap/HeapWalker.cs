using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Locks;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Heap;

public sealed class TypeAggregate
{
    public required ulong MethodTable { get; init; }
    public required string Name { get; init; }
    public long Count { get; set; }
    public long Size { get; set; }
    public long LohSize { get; set; }

    /// <summary>Instances reachable from a GC root; null until the reachability mark has run (then <see cref="Count"/> includes garbage).</summary>
    public long? LiveCount { get; set; }

    public long? LiveSize { get; set; }

    /// <summary>Live instances when known, otherwise every instance on the heap.</summary>
    public long Live => LiveCount ?? Count;

    public bool IsApp { get; init; }
}

public sealed class HeapModel
{
    public required HeapOverview Overview { get; init; }
    public required IReadOnlyList<TypeAggregate> Types { get; init; }
    public required long FreeBytes { get; init; }
    public required long LohFreeBytes { get; init; }
    public required long LohBytes { get; init; }

    /// <summary>Object count and bytes per generation (Gen0/1/2, LOH, POH, Frozen).</summary>
    public required IReadOnlyDictionary<string, (long Count, long Size)> GenerationStats { get; init; }

    /// <summary>Every live object in address order, captured during the walk so the reference index doesn't need a second walk.</summary>
    public required ObjectTable Table { get; init; }

    public IEnumerable<TypeStat> TypeStats => Types.Select(t => new TypeStat(t.Name, t.Count, t.Size));

    /// <summary>Bytes reachable from a GC root; null until the reachability mark has run.</summary>
    public long? LiveBytes { get; private set; }

    /// <summary>Fills the live counts per type from the reference index's reachability mark.</summary>
    public void ApplyLiveness(HeapIndex index)
    {
        if (!index.LivenessKnown)
        {
            return;
        }

        Dictionary<ulong, TypeAggregate> byMt = Types.ToDictionary(t => t.MethodTable);
        foreach (TypeAggregate t in Types)
        {
            t.LiveCount = 0;
            t.LiveSize = 0;
        }

        (long Count, long Size)[] stats = index.LiveByType();
        long bytes = 0;
        for (int tid = 0; tid < stats.Length; tid++)
        {
            if (byMt.TryGetValue(index.Types[tid].MethodTable, out TypeAggregate? agg))
            {
                agg.LiveCount += stats[tid].Count;
                agg.LiveSize += stats[tid].Size;
            }

            bytes += stats[tid].Size;
        }

        LiveBytes = bytes;
    }
}

/// <summary>
/// One pass over every object, segment by segment, with byte-accurate progress
/// ("Walking the heap · 1.48 / 2.38 GB"). Aggregates by method table, so the walk never
/// materializes a type name per object, and never ships objects anywhere: only aggregates
/// leave the worker.
/// </summary>
public static class HeapWalker
{
    public static HeapOverview QuickOverview(ClrHeap heap)
    {
        Dictionary<string, long> gens = new();
        long total = 0;
        foreach (ClrSegment seg in heap.Segments)
        {
            total += (long)seg.ObjectRange.Length;
            foreach ((string name, long bytes) in GenerationsOf(seg))
            {
                gens[name] = gens.GetValueOrDefault(name) + bytes;
            }
        }

        return new HeapOverview(total, 0, 0, OrderGenerations(gens), Walked: false);
    }

    public static HeapModel Walk(
        ClrRuntime runtime,
        IReadOnlySet<ulong> unnamedLocks,
        Action<long, long> progress,
        CancellationToken ct,
        out Dictionary<ulong, string> lockNames)
    {
        ClrHeap heap = runtime.Heap;
        Dictionary<ulong, TypeAggregate> types = new();
        lockNames = [];
        // Address order, so the object table comes out sorted (segments never overlap).
        List<ClrSegment> segments = heap.Segments.OrderBy(s => s.ObjectRange.Start).ToList();
        long totalBytes = segments.Sum(s => (long)s.ObjectRange.Length);
        long done = 0;
        long objects = 0;
        long free = 0;
        long lohFree = 0;
        long lohBytes = 0;
        Dictionary<string, long> gens = new();
        long lastReport = 0L;
        long[] genCounts = new long[6];
        long[] genSizes = new long[6];
        ObjectTable table = new(estimate: (int)Math.Min(int.MaxValue / 2, Math.Max(1024, totalBytes / 96)));

        foreach (ClrSegment seg in segments)
        {
            bool isLoh = seg.Kind == GCSegmentKind.Large;
            foreach ((string name, long bytes) in GenerationsOf(seg))
            {
                gens[name] = gens.GetValueOrDefault(name) + bytes;
            }

            // Carefully: a thread caught mid-allocation leaves a hole, and the plain walk drops everything after it.
            foreach (ClrObject obj in seg.EnumerateObjects(carefully: true))
            {
                if ((objects & 0x3fff) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    long position = done + (long)(obj.Address - seg.ObjectRange.Start);
                    if (position - lastReport > 4 * 1024 * 1024)
                    {
                        progress(position, totalBytes);
                        lastReport = position;
                    }
                }

                if (!obj.IsValid || obj.Type is null)
                {
                    continue;
                }

                long size = (long)obj.Size;
                if (obj.IsFree)
                {
                    free += size;
                    if (isLoh)
                    {
                        lohFree += size;
                    }

                    continue;
                }

                objects++;
                if (!types.TryGetValue(obj.Type.MethodTable, out TypeAggregate? agg))
                {
                    agg = new TypeAggregate { MethodTable = obj.Type.MethodTable, Name = obj.Type.Name ?? "<unknown type>", IsApp = FrameClassifier.IsAppType(obj.Type.Name, obj.Type.Module) };
                    types[obj.Type.MethodTable] = agg;
                }

                agg.Count++;
                agg.Size += size;
                byte gen = HeapIndex.GenerationOf(seg, obj.Address);
                genCounts[gen]++;
                genSizes[gen] += size;
                table.Add(obj.Address, obj.Type, size, gen);
                if (isLoh)
                {
                    agg.LohSize += size;
                    lohBytes += size;
                }

                if (unnamedLocks.Count > lockNames.Count && obj.Type.ContainsPointers)
                {
                    foreach (ClrReference reference in obj.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: false))
                    {
                        if (unnamedLocks.Contains(reference.Object.Address) && reference.Field is { } field && !lockNames.ContainsKey(reference.Object.Address))
                        {
                            lockNames[reference.Object.Address] = $"{FrameClassifier.ShortTypeName(obj.Type.Name)}.{LockModelBuilder.CleanFieldName(field.Name)}";
                        }
                    }
                }
            }

            done += (long)seg.ObjectRange.Length;
            progress(done, totalBytes);
        }

        List<TypeAggregate> sorted = types.Values.OrderByDescending(t => t.Size).ToList();
        long walkedTotal = sorted.Sum(t => t.Size);
        return new HeapModel
        {
            Overview = new HeapOverview(walkedTotal, objects, sorted.Count, OrderGenerations(gens), Walked: true),
            Types = sorted,
            FreeBytes = free,
            LohFreeBytes = lohFree,
            LohBytes = lohBytes,
            GenerationStats = Enumerable.Range(0, 6).Where(g => genCounts[g] > 0)
                .ToDictionary(g => HeapIndex.GenerationName((byte)g), g => (genCounts[g], genSizes[g])),
            Table = table,
        };
    }

    private static IEnumerable<(string, long)> GenerationsOf(ClrSegment seg)
    {
        switch (seg.Kind)
        {
            case GCSegmentKind.Large:
                yield return ("LOH", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Pinned:
                yield return ("POH", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Frozen:
                yield return ("Frozen", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Generation0:
                yield return ("Gen0", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Generation1:
                yield return ("Gen1", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Generation2:
                yield return ("Gen2", (long)seg.ObjectRange.Length);
                break;
            case GCSegmentKind.Ephemeral:
                yield return ("Gen0", (long)seg.Generation0.Length);
                yield return ("Gen1", (long)seg.Generation1.Length);
                yield return ("Gen2", (long)seg.Generation2.Length);
                break;
        }
    }

    private static readonly string[] GenerationOrder = ["Gen0", "Gen1", "Gen2", "LOH", "POH", "Frozen"];

    private static IReadOnlyList<GenerationSize> OrderGenerations(Dictionary<string, long> gens) =>
        GenerationOrder
            .Where(gens.ContainsKey)
            .Select(g => new GenerationSize(g, gens[g]))
            .ToList();
}
