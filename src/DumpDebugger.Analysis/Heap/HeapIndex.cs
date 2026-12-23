using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Heap;

/// <summary>
/// Every live object as parallel arrays in address order, filled during the heap walk so the
/// reference index never needs a second walk. About 21 bytes per object.
/// </summary>
public sealed class ObjectTable(int estimate)
{
    private readonly Dictionary<ulong, int> _typeIdByMt = [];
    private ulong[] _addresses = new ulong[estimate];
    private int[] _typeIds = new int[estimate];
    private long[] _sizes = new long[estimate];
    private byte[] _gens = new byte[estimate];

    public int Count { get; private set; }

    public List<ClrType> Types { get; } = [];

    public void Add(ulong address, ClrType type, long size, byte generation)
    {
        if (Count == _addresses.Length)
        {
            int grow = Math.Max(1024, _addresses.Length + (_addresses.Length / 2));
            Array.Resize(ref _addresses, grow);
            Array.Resize(ref _typeIds, grow);
            Array.Resize(ref _sizes, grow);
            Array.Resize(ref _gens, grow);
        }

        if (!_typeIdByMt.TryGetValue(type.MethodTable, out int tid))
        {
            tid = Types.Count;
            Types.Add(type);
            _typeIdByMt[type.MethodTable] = tid;
        }

        _addresses[Count] = address;
        _typeIds[Count] = tid;
        _sizes[Count] = size;
        _gens[Count] = generation;
        Count++;
    }

    /// <summary>Trims the arrays to size and hands them over (the table is not used afterwards).</summary>
    public (ulong[] Addresses, int[] TypeIds, long[] Sizes, byte[] Gens) Seal()
    {
        Array.Resize(ref _addresses, Count);
        Array.Resize(ref _typeIds, Count);
        Array.Resize(ref _sizes, Count);
        Array.Resize(ref _gens, Count);
        return (_addresses, _typeIds, _sizes, _gens);
    }
}

/// <summary>GC roots for the reachability mark: root object addresses, and dependent-handle pairs.</summary>
public sealed record LivenessRoots(IEnumerable<ulong> Roots, IEnumerable<(ulong Primary, ulong Secondary)> Dependents)
{
    /// <summary>
    /// Every root that keeps an object alive: stack locals, strong, pinned and ref-counted handles,
    /// and static fields. The finalizer queue is left out: an object only it holds is already dead.
    /// </summary>
    public static LivenessRoots From(ClrRuntime runtime, IEnumerable<ulong> statics)
    {
        IEnumerable<ulong> Roots()
        {
            foreach (ClrRoot root in runtime.Heap.EnumerateRoots())
            {
                if (root.RootKind != ClrRootKind.FinalizerQueue && runtime.Heap.ObjectOf(root).Address is var address and not 0)
                {
                    yield return address;
                }
            }

            foreach (ulong s in statics)
            {
                yield return s;
            }
        }

        return new LivenessRoots(Roots(), DependentsOf(runtime));
    }

    /// <summary>Dependent handles: each secondary lives as long as its primary.</summary>
    public static IEnumerable<(ulong Primary, ulong Secondary)> DependentsOf(ClrRuntime runtime)
    {
        foreach (ClrHandle handle in runtime.EnumerateHandles())
        {
            if (handle.HandleKind == ClrHandleKind.Dependent && handle.Object.Address != 0 && handle.Dependent.Address != 0)
            {
                yield return (handle.Object.Address, handle.Dependent.Address);
            }
        }
    }
}

/// <summary>
/// Compact, read-only index of every object (live, and garbage not yet collected) plus the reverse-reference graph, built the
/// first time something needs "who references this?" (referrers, GC-root paths, owner-aware
/// naming, instances of a type). Objects are numbered by address; reverse references are stored
/// CSR-style as int arrays (<see cref="RefStart"/>/<see cref="RefSources"/>), so N objects with
/// E references cost about 21·N + 4·(N + E) bytes rather than a collection per object.
/// </summary>
public sealed class HeapIndex
{
    private HeapIndex(ulong[] addresses, int[] typeIds, long[] sizes, byte[] generations, List<ClrType> types, int[] refStart, int[] refSources, bool[]? live)
    {
        _live = live;
        Addresses = addresses;
        TypeIds = typeIds;
        Sizes = sizes;
        Generations = generations;
        Types = types;
        RefStart = refStart;
        RefSources = refSources;
    }

    public ulong[] Addresses { get; }

    public int[] TypeIds { get; }

    public long[] Sizes { get; }

    /// <summary>0,1,2 = gen; 3 = LOH; 4 = POH; 5 = frozen.</summary>
    public byte[] Generations { get; }

    public List<ClrType> Types { get; }

    public int[] RefStart { get; }

    public int[] RefSources { get; }

    public int Count => Addresses.Length;

    private readonly bool[]? _live;

    /// <summary>
    /// True when the reachability mark ran and looks sound, so <see cref="IsLive"/> separates
    /// live objects from garbage the GC hadn't collected yet. When false every object counts as live.
    /// </summary>
    public bool LivenessKnown => _live is not null;

    /// <summary>
    /// Whether object <paramref name="index"/> is reachable from a GC root (a stack local, a static,
    /// a strong or pinned handle, or a dependent handle whose owner is reachable). Objects only kept
    /// by the finalizer queue count as garbage. Always true when <see cref="LivenessKnown"/> is false.
    /// </summary>
    public bool IsLive(int index) => _live is null || _live[index];

    /// <summary>Live objects and their bytes per type id (all objects when liveness is unknown).</summary>
    public (long Count, long Size)[] LiveByType()
    {
        (long Count, long Size)[] stats = new (long Count, long Size)[Types.Count];
        for (int i = 0; i < Count; i++)
        {
            if (IsLive(i))
            {
                ref (long Count, long Size) s = ref stats[TypeIds[i]];
                s.Count++;
                s.Size += Sizes[i];
            }
        }

        return stats;
    }

    /// <summary>The object containing <paramref name="address"/>: an exact match, or the object whose range holds an interior pointer.</summary>
    public int IndexContaining(ulong address) => IndexContaining(Addresses, Sizes, address);

    private static int IndexContaining(ulong[] addresses, long[] sizes, ulong address)
    {
        int i = Array.BinarySearch(addresses, address);
        if (i >= 0)
        {
            return i;
        }

        int before = ~i - 1;
        return before >= 0 && address < addresses[before] + (ulong)Math.Max(1, sizes[before]) ? before : -1;
    }

    public long EdgeCount => RefSources.LongLength;

    public int IndexOf(ulong address)
    {
        int i = Array.BinarySearch(Addresses, address);
        return i >= 0 ? i : -1;
    }

    public ReadOnlySpan<int> ReferrersOf(int index) => RefSources.AsSpan(RefStart[index], RefStart[index + 1] - RefStart[index]);

    public ClrType TypeOf(int index) => Types[TypeIds[index]];

    public static string GenerationName(byte g) => g switch
    {
        0 => "Gen0",
        1 => "Gen1",
        2 => "Gen2",
        3 => "LOH",
        4 => "POH",
        5 => "Frozen",
        _ => "?",
    };

    public static byte GenerationOf(ClrSegment seg, ulong address) => seg.Kind switch
    {
        GCSegmentKind.Generation0 => 0,
        GCSegmentKind.Generation1 => 1,
        GCSegmentKind.Generation2 => 2,
        GCSegmentKind.Large => 3,
        GCSegmentKind.Pinned => 4,
        GCSegmentKind.Frozen => 5,
        GCSegmentKind.Ephemeral => seg.Generation0.Contains(address) ? (byte)0 : seg.Generation1.Contains(address) ? (byte)1 : (byte)2,
        _ => 2,
    };

    /// <summary>
    /// Builds the reverse-reference graph over the walk's object table. The reference pass is
    /// split across cores when ClrMD reports the runtime as thread-safe; each chunk collects its
    /// own edges, then one counting sort produces the CSR arrays.
    /// </summary>
    public static HeapIndex Build(ClrHeap heap, ObjectTable table, Action<string, double> progress, CancellationToken ct, LivenessRoots? roots = null)
    {
        List<ClrType> types = table.Types;
        (ulong[] addr, int[] tids, long[] sizes, byte[] gens) = table.Seal();
        int n = addr.Length;
        int workers = heap.Runtime.IsThreadSafe ? Math.Clamp(Environment.ProcessorCount, 1, 16) : 1;
        int chunk = (n + workers - 1) / Math.Max(1, workers);
        (int[] Src, int[] Dst, int Count)[] edges = new (int[] Src, int[] Dst, int Count)[workers];
        long processed = 0;

        void Run(int w)
        {
            int from = w * chunk;
            int to = Math.Min(n, from + chunk);
            int[] src = new int[Math.Max(16, (to - from) * 2)];
            int[] dst = new int[src.Length];
            int count = 0;
            for (int i = from; i < to; i++)
            {
                if ((i & 0x3fff) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    long p = Interlocked.Add(ref processed, 0x4000);
                    if (w == 0)
                    {
                        progress("Indexing references", Math.Min(1, (double)p / Math.Max(1, n)));
                    }
                }

                ClrType type = types[tids[i]];
                if (!type.ContainsPointers)
                {
                    continue;
                }

                foreach (ulong target in heap.GetObject(addr[i], type).EnumerateReferenceAddresses(carefully: false, considerDependantHandles: false))
                {
                    int j = Array.BinarySearch(addr, target);
                    if (j < 0 || j == i)
                    {
                        continue;
                    }

                    if (count == src.Length)
                    {
                        Array.Resize(ref src, src.Length * 2);
                        Array.Resize(ref dst, dst.Length * 2);
                    }

                    src[count] = i;
                    dst[count] = j;
                    count++;
                }
            }

            edges[w] = (src, dst, count);
        }

        if (workers == 1)
        {
            Run(0);
        }
        else
        {
            Parallel.For(0, workers, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = workers }, Run);
        }

        bool[]? live = null;
        if (roots is not null)
        {
            progress("Marking reachable objects", 0);
            live = MarkLive(addr, sizes, gens, edges, chunk, roots, ct);
        }

        int[] start = new int[n + 1];
        foreach ((_, int[] dst, int count) in edges)
        {
            for (int e = 0; e < count; e++)
            {
                start[dst[e] + 1]++;
            }
        }

        for (int i = 0; i < n; i++)
        {
            start[i + 1] += start[i];
        }

        int[] fill = (int[])start.Clone();
        int[] sources = new int[start[n]];
        foreach ((int[] src, int[] dst, int count) in edges)
        {
            for (int e = 0; e < count; e++)
            {
                sources[fill[dst[e]]++] = src[e];
            }
        }

        progress("Indexed", 1);
        return new HeapIndex(addr, tids, sizes, gens, types, start, sources, live);
    }

    /// <summary>
    /// A forward mark from the GC roots over the edges the reference pass collected. Each worker's
    /// edges are already grouped by source in ascending order (it walked its range of objects in
    /// order), so the forward adjacency needs only a start offset per object, not a copy of the edges.
    /// Returns null when the mark can't be trusted (no roots, or almost nothing reached on a big
    /// heap), so callers fall back to counting every object.
    /// </summary>
    private static bool[]? MarkLive(ulong[] addr, long[] sizes, byte[] gens, (int[] Src, int[] Dst, int Count)[] edges, int chunk, LivenessRoots roots, CancellationToken ct)
    {
        int n = addr.Length;
        if (n == 0)
        {
            return null;
        }

        // first[i]: where object i's outgoing edges start in its worker's arrays.
        int[] first = new int[n];
        for (int w = 0; w < edges.Length; w++)
        {
            int from = w * chunk;
            int to = Math.Min(n, from + chunk);
            (int[] src, _, int count) = edges[w];
            int p = 0;
            for (int i = from; i < to; i++)
            {
                first[i] = p;
                while (p < count && src[p] == i)
                {
                    p++;
                }
            }
        }

        bool[] live = new bool[n];
        Stack<int> stack = new();
        int seeded = 0;

        int Find(ulong address) => IndexContaining(addr, sizes, address);

        void Seed(int i)
        {
            if (i >= 0 && !live[i])
            {
                live[i] = true;
                stack.Push(i);
                seeded++;
            }
        }

        void Drain()
        {
            int steps = 0;
            while (stack.Count > 0)
            {
                if ((++steps & 0xffff) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                int i = stack.Pop();
                int w = Math.Min(edges.Length - 1, i / Math.Max(1, chunk));
                (int[] src, int[] dst, int count) = edges[w];
                for (int e = first[i]; e < count && src[e] == i; e++)
                {
                    int j = dst[e];
                    if (!live[j])
                    {
                        live[j] = true;
                        stack.Push(j);
                    }
                }
            }
        }

        foreach (ulong address in roots.Roots)
        {
            Seed(Find(address));
        }

        if (seeded == 0)
        {
            return null;
        }

        // The runtime keeps its own tables (the handles behind RuntimeType objects, static storage)
        // on the pinned and frozen heaps without a root ClrMD reports. Frozen objects are immortal,
        // and pinned-heap objects are almost always long-lived, so treat both as roots: this errs
        // toward calling an object live, never toward hiding a real one.
        for (int i = 0; i < n; i++)
        {
            if (gens[i] is 4 or 5)
            {
                Seed(i);
            }
        }

        Drain();

        // Dependent handles (ConditionalWeakTable): the secondary lives while the primary does.
        // Repeat until nothing changes, since one dependent can make another's primary live.
        List<(int Primary, int Secondary)> dependents = roots.Dependents.Select(d => (Primary: Find(d.Primary), Secondary: Find(d.Secondary)))
            .Where(d => d.Primary >= 0 && d.Secondary >= 0).ToList();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach ((int primary, int secondary) in dependents)
            {
                if (live[primary] && !live[secondary])
                {
                    Seed(secondary);
                    Drain();
                    changed = true;
                }
            }
        }

        // A mark that reaches almost nothing means roots went missing (an odd runtime or a damaged
        // dump): even an idle console app keeps a few thousand objects alive, so don't trust it.
        // A heap that is mostly garbage is normal (a burst between gen 2 collections) and is kept.
        int reached = 0;
        foreach (bool l in live)
        {
            if (l)
            {
                reached++;
            }
        }

        return n > 20_000 && reached < 500 ? null : live;
    }
}
