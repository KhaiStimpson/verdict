using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Heap;

public static class RootObjects
{
    /// <summary>
    /// The object a root keeps alive. A root can point inside an object, such as at a string's
    /// characters. ClrMD finds the object by walking up to it, and gets it wrong when a hole left
    /// by a thread caught mid-allocation is in the way, so this walks on past the hole.
    /// </summary>
    public static ClrObject ObjectOf(this ClrHeap heap, ClrRoot root)
    {
        if (root.Object.IsValid || root.Address == 0)
        {
            return root.Object;
        }

        ulong pointer = heap.Runtime.DataTarget.DataReader.ReadPointer(root.Address);
        if (heap.GetSegmentByAddress(pointer) is null)
        {
            return root.Object;
        }

        ClrObject before = heap.FindPreviousObjectOnSegment(pointer, carefully: true);
        return before.IsValid && pointer < before.Address + before.Size ? before : root.Object;
    }
}
