using DumpDebugger.Analysis.Findings;
using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Threads;

/// <summary>
/// Reads the managed thread pool's queues (.NET Core portable pool): the global
/// <c>ThreadPoolWorkQueue.workItems</c> (plus high/low priority and assignable queues) and every
/// thread's local work-stealing queue. Counts come from each ConcurrentQueue segment's head and
/// tail indexes, so nothing is enumerated item by item. Returns null where the layout isn't
/// recognised (.NET Framework, Windows thread pool), and the vitals then say "unknown".
/// </summary>
public static class ThreadPoolInspector
{
    public static ThreadPoolStats Read(ClrRuntime runtime)
    {
        ClrThreadPool? pool = runtime.ThreadPool;
        int? queued = null;
        try
        {
            queued = CountQueued(runtime);
        }
        catch
        {
            // Unknown layout: leave it out rather than guess.
        }

        return new ThreadPoolStats(queued, pool?.MinThreads, pool?.MaxThreads);
    }

    private static int? CountQueued(ClrRuntime runtime)
    {
        ClrType? poolType = runtime.BaseClassLibrary.GetTypeByName("System.Threading.ThreadPool");
        ClrStaticField? field = poolType?.GetStaticFieldByName("s_workQueue");
        if (field is null)
        {
            return null;
        }

        ClrObject queue = default;
        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            queue = field.ReadObject(domain);
            if (!queue.IsNull)
            {
                break;
            }
        }

        if (queue.IsNull || !queue.IsValid)
        {
            return null;
        }

        int total = 0;
        foreach (string name in new[] { "workItems", "highPriorityWorkItems", "lowPriorityWorkItems" })
        {
            if (queue.TryReadObjectField(name, out ClrObject q) && !q.IsNull)
            {
                total += ConcurrentQueueCount(q);
            }
        }

        if (queue.TryReadObjectField("_assignableWorkItemQueues", out ClrObject assignable) && assignable is { IsNull: false, IsArray: true })
        {
            ClrArray array = assignable.AsArray();
            for (int i = 0; i < array.Length; i++)
            {
                ClrObject item = ReadArrayElement(assignable, i);
                if (!item.IsNull)
                {
                    total += ConcurrentQueueCount(item);
                }
            }
        }

        // Per-thread local queues: WorkStealingQueueList._queues.
        ClrType? listType = runtime.BaseClassLibrary.GetTypeByName("System.Threading.ThreadPoolWorkQueue+WorkStealingQueueList");
        ClrStaticField? queuesField = listType?.GetStaticFieldByName("_queues");
        if (queuesField is not null)
        {
            foreach (ClrAppDomain domain in runtime.AppDomains)
            {
                ClrObject locals = queuesField.ReadObject(domain);
                if (locals is not { IsNull: false, IsArray: true })
                {
                    continue;
                }

                ClrArray array = locals.AsArray();
                for (int i = 0; i < array.Length; i++)
                {
                    ClrObject wsq = ReadArrayElement(locals, i);
                    if (!wsq.IsNull)
                    {
                        total += Math.Max(0, wsq.ReadField<int>("m_tailIndex") - wsq.ReadField<int>("m_headIndex"));
                    }
                }

                break;
            }
        }

        return total;
    }

    /// <summary>Items in a <c>ConcurrentQueue&lt;T&gt;</c>, from each segment's head and tail.</summary>
    internal static int ConcurrentQueueCount(ClrObject queue)
    {
        int count = 0;
        if (!queue.TryReadObjectField("_head", out ClrObject segment))
        {
            return 0;
        }

        for (int hops = 0; !segment.IsNull && hops < 10_000; hops++)
        {
            ClrObject slots = segment.ReadObjectField("_slots");
            int length = slots.IsNull ? 0 : slots.AsArray().Length;
            ClrValueType ht = segment.Type!.GetFieldByName("_headAndTail")!.ReadStruct(segment.Address, false);
            int head = ht.ReadField<int>("Head");
            int tail = ht.ReadField<int>("Tail");
            if (segment.ReadField<bool>("_frozenForEnqueues"))
            {
                tail -= length * 2; // FreezeOffset
            }

            count += Math.Clamp(tail - head, 0, length);
            segment = segment.ReadObjectField("_nextSegment");
        }

        return count;
    }

    private static ClrObject ReadArrayElement(ClrObject array, int index)
    {
        IDataReader reader = array.Type!.Heap.Runtime.DataTarget.DataReader;
        ulong at = array.Address + (ulong)(2 * reader.PointerSize) + (ulong)(index * reader.PointerSize);
        ulong target = reader.ReadPointer(at);
        return target == 0 ? default : array.Type.Heap.GetObject(target);
    }
}
