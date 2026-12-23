using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Contoso.Scenarios;

namespace Contoso.Torn
{
    public sealed record OrderBefore(int Id);

    public sealed record OrderAfter(int Id);

    /// <summary>Behind the hole, and kept alive only by a ref local that points inside it.</summary>
    public sealed class HeldFromInside
    {
        public long Padding = 1;
        public long Payload = 42;
    }
}

namespace Contoso.Scenarios
{
    using Contoso.Torn;

    /// <summary>
    /// A dump can catch a thread between reserving memory and writing the object's header, which
    /// leaves bytes no heap walk can read. This writes such a hole on purpose. A garbage
    /// collection would now crash the process, so the capture has to come next.
    /// </summary>
    public static class TornHeapScenario
    {
        private static object? s_before;
        private static object? s_after;

        public static Task RunAsync()
        {
            using ManualResetEventSlim torn = new();
            new Thread(() => TearAndHold(torn)) { IsBackground = true }.Start();
            torn.Wait();
            return ScenarioCatalog.ReadyAndParkAsync();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ref long PointInside() => ref new HeldFromInside().Payload;

        private static void TearAndHold(ManualResetEventSlim torn)
        {
            GC.Collect();
            OrderBefore[] before = new OrderBefore[1000];
            OrderAfter[] after = new OrderAfter[1000];
            for (int i = 0; i < before.Length; i++)
            {
                before[i] = new OrderBefore(i);
            }

            byte[] hole = new byte[64];
            for (int i = 0; i < after.Length; i++)
            {
                after[i] = new OrderAfter(i);
            }

            (s_before, s_after) = (before, after);
            ref long inside = ref PointInside();

            // An array's data starts two words after its type pointer.
            ref nint data = ref Unsafe.As<byte, nint>(ref MemoryMarshal.GetArrayDataReference(hole));
            Unsafe.Subtract(ref data, 2) = 0;
            torn.Set();
            Thread.Sleep(Timeout.Infinite);
            inside++;
        }
    }
}
