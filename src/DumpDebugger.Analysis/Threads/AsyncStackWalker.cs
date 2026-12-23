using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Threads;

/// <summary>
/// Async "logical stacks" (like <c>dumpasync</c>): an awaiting method has no thread, so its
/// stack lives on the heap as a chain of async state-machine boxes. Each pending box's
/// <c>m_continuationObject</c> points (directly, via a MoveNext delegate, or via a task
/// continuation) at the box that awaits it. Chains start at boxes nothing pending awaits on
/// (the innermost operations) and are grouped by method sequence and what they're waiting for.
/// </summary>
public static class AsyncStackWalker
{
    private const int CompletedMask = 0x1000000 | 0x200000 | 0x400000; // RAN_TO_COMPLETION | FAULTED | CANCELED
    private const int MaxDepth = 40;

    /// <summary>How <see cref="AsyncStackGroup.Awaiting"/> reads when the awaited task is a bare promise: only a TaskCompletionSource can complete it.</summary>
    public const string UncompletedTask = "a Task nobody has completed (e.g. a TaskCompletionSource)";

    public static AsyncStacksResult Walk(ClrRuntime runtime, HeapIndex index, CancellationToken ct)
    {
        ClrHeap heap = runtime.Heap;
        HashSet<int> boxTypes = new();
        for (int t = 0; t < index.Types.Count; t++)
        {
            if (index.Types[t].Name?.Contains("StateMachineBox<", StringComparison.Ordinal) == true)
            {
                boxTypes.Add(t);
            }
        }

        Dictionary<ulong, ClrObject> pending = new();
        for (int i = 0; i < index.Count; i++)
        {
            if (!boxTypes.Contains(index.TypeIds[i]))
            {
                continue;
            }

            if ((i & 0xfff) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            ClrObject box = heap.GetObject(index.Addresses[i]);
            if (box.TryReadField<int>("m_stateFlags", out int flags) && (flags & CompletedMask) == 0)
            {
                pending[box.Address] = box;
            }
        }

        Dictionary<ulong, ulong> parent = new();
        foreach (ClrObject box in pending.Values)
        {
            foreach (ulong p in Continuations(box))
            {
                if (pending.ContainsKey(p) && p != box.Address)
                {
                    parent[box.Address] = p;
                    break;
                }
            }
        }

        HashSet<ulong> awaited = parent.Values.ToHashSet();
        Dictionary<string, (List<string> Frames, string? FirstApp, string Awaiting, List<ulong> Samples, int Count)> groups = new();
        foreach (ulong leaf in pending.Keys.Where(b => !awaited.Contains(b)))
        {
            List<string> frames = new();
            string? firstApp = null;
            HashSet<ulong> seen = new();
            for (ulong cur = leaf; seen.Add(cur) && frames.Count < MaxDepth;)
            {
                string method = MethodOf(pending[cur]);
                frames.Add(method);
                if (firstApp is null && IsApp(pending[cur]))
                {
                    firstApp = method;
                }
                if (!parent.TryGetValue(cur, out cur))
                {
                    break;
                }
            }

            string awaiting = Awaiting(pending[leaf]);
            string key = string.Join('|', frames) + "#" + awaiting;
            if (!groups.TryGetValue(key, out (List<string> Frames, string? FirstApp, string Awaiting, List<ulong> Samples, int Count) g))
            {
                g = (frames, firstApp, awaiting, [], 0);
            }

            if (g.Samples.Count < 5)
            {
                g.Samples.Add(leaf);
            }

            groups[key] = (g.Frames, g.FirstApp, g.Awaiting, g.Samples, g.Count + 1);
        }

        List<AsyncStackGroup> result = groups.Values
            .Select(g => new AsyncStackGroup(
                g.Count,
                g.Frames,
                g.Awaiting,
                g.FirstApp,
                g.Samples))
            .OrderByDescending(g => g.FirstAppFrame is not null)
            .ThenByDescending(g => g.Count)
            .ToList();
        return new AsyncStacksResult(result, pending.Count);
    }

    private static IEnumerable<ulong> Continuations(ClrObject box)
    {
        if (!box.TryReadObjectField("m_continuationObject", out ClrObject cont) || cont.IsNull || !cont.IsValid)
        {
            yield break;
        }

        foreach (ulong target in Resolve(cont, 0))
        {
            yield return target;
        }
    }

    private static IEnumerable<ulong> Resolve(ClrObject cont, int depth)
    {
        if (cont.IsNull || !cont.IsValid || cont.Type is null || depth > 3)
        {
            yield break;
        }

        string name = cont.Type.Name ?? "";
        if (name.Contains("StateMachineBox<", StringComparison.Ordinal))
        {
            yield return cont.Address;
            yield break;
        }

        if (cont.IsDelegate)
        {
            ClrObject? target = cont.AsDelegate().GetDelegateTarget()?.TargetObject;
            if (target is { IsNull: false } t)
            {
                foreach (ulong r in Resolve(t, depth + 1))
                {
                    yield return r;
                }
            }

            yield break;
        }

        if (name.Contains("Continuation", StringComparison.Ordinal))
        {
            foreach (string field in new[] { "m_action", "m_task", "_stateMachine" })
            {
                if (cont.TryReadObjectField(field, out ClrObject inner) && !inner.IsNull)
                {
                    foreach (ulong r in Resolve(inner, depth + 1))
                    {
                        yield return r;
                    }
                }
            }

            yield break;
        }

        if (name.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) && cont.TryReadObjectField("_items", out ClrObject items) && items.IsArray)
        {
            foreach (ClrObject item in items.EnumerateReferences(carefully: false, considerDependantHandles: false))
            {
                foreach (ulong r in Resolve(item, depth + 1))
                {
                    yield return r;
                }
            }
        }
    }

    /// <summary>The async state-machine boxes that resume when <paramref name="task"/> completes: the methods awaiting it.</summary>
    public static IEnumerable<ClrObject> Awaiters(ClrObject task)
    {
        ClrHeap? heap = task.Type?.Heap;
        if (heap is null)
        {
            yield break;
        }

        foreach (ulong address in Continuations(task))
        {
            if (address != task.Address)
            {
                yield return heap.GetObject(address);
            }
        }
    }

    /// <summary>A task that hasn't completed, faulted or been canceled.</summary>
    public static bool IsPending(ClrObject task) =>
        task.TryReadField<int>("m_stateFlags", out int flags) && (flags & CompletedMask) == 0;

    public static bool IsApp(ClrObject box)
    {
        ClrType? smType = StateMachineType(box);
        return smType is not null && FrameClassifier.IsAppType(smType.Name, smType.Module);
    }

    public static string MethodOf(ClrObject box) => StateMachineType(box) is { } t ? FrameClassifier.AsyncMethodName(t.Name ?? "?") : "?";

    /// <summary>
    /// The state machine's real type. Release builds embed it as a struct (the field's type);
    /// Debug builds use a class, and shared generic boxes declare the field as <c>__Canon</c>, so
    /// the object it points at has to be read.
    /// </summary>
    public static ClrType? StateMachineType(ClrObject box)
    {
        ClrInstanceField? field = box.Type?.GetFieldByName("StateMachine");
        if (field is null)
        {
            return null;
        }

        if (field.ElementType == ClrElementType.Struct)
        {
            return field.Type;
        }

        ClrObject sm = field.ReadObject(box.Address, false);
        return sm.IsNull ? field.Type : sm.Type;
    }

    /// <summary>What the innermost box is awaiting, from the awaiter fields of its state machine.</summary>
    private static string Awaiting(ClrObject box) => AwaitedObject(box) is { } awaited ? Describe(awaited) : "something";

    /// <summary>What a suspended state-machine box is awaiting, phrased as in the async stacks view.</summary>
    public static string DescribeAwaited(ClrObject box) => Awaiting(box);

    /// <summary>The object (usually a task) a suspended state-machine box is awaiting, read from its awaiter fields.</summary>
    public static ClrObject? AwaitedObject(ClrObject box)
    {
        try
        {
            ClrInstanceField? smField = box.Type?.GetFieldByName("StateMachine");
            ClrType? smType = StateMachineType(box);
            if (smField is null || smType is null)
            {
                return null;
            }

            bool isStruct = smField.ElementType == ClrElementType.Struct;
            ulong smAddress;
            bool interior;
            if (isStruct)
            {
                smAddress = smField.ReadStruct(box.Address, false).Address;
                interior = true;
            }
            else
            {
                smAddress = smField.ReadObject(box.Address, false).Address;
                interior = false;
            }

            foreach (ClrInstanceField f in smType.Fields.Where(f => f.Name?.StartsWith("<>u__", StringComparison.Ordinal) == true))
            {
                ClrObject? task = FindObject(box.Type!.Heap, f, smAddress, interior, 0);
                if (task is { } t)
                {
                    return t;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static ClrObject? FindObject(ClrHeap heap, ClrInstanceField f, ulong address, bool interior, int depth)
    {
        if (f.IsObjectReference)
        {
            ClrObject o = f.ReadObject(address, interior);
            return o.IsNull ? null : o;
        }

        if (f.ElementType == ClrElementType.Struct && depth < 3 && f.Type is not null)
        {
            ClrValueType vt = f.ReadStruct(address, interior);
            foreach (ClrInstanceField inner in f.Type.Fields)
            {
                if (FindObject(heap, inner, vt.Address, true, depth + 1) is { } o)
                {
                    return o;
                }
            }
        }

        return null;
    }

    private static string Describe(ClrObject awaited)
    {
        string name = awaited.Type?.Name ?? "";
        if (name.Contains("DelayPromise", StringComparison.Ordinal))
        {
            return "Task.Delay";
        }

        if (name.Contains("Socket", StringComparison.Ordinal))
        {
            return "a socket read or write";
        }

        if (name.Contains("SemaphoreSlim", StringComparison.Ordinal))
        {
            return "SemaphoreSlim.WaitAsync";
        }

        if (name.Contains("StateMachineBox<", StringComparison.Ordinal))
        {
            return MethodOf(awaited);
        }

        if (name.StartsWith("System.Threading.Tasks.Task", StringComparison.Ordinal))
        {
            return UncompletedTask;
        }

        return FrameClassifier.ShortTypeName(name);
    }
}
