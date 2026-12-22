using System.Runtime.CompilerServices;
using Contoso.Scenarios;

namespace Contoso.Inspector
{
    /// <summary>One field per shape the object inspector has to decode by hand.</summary>
    public sealed class Specimen
    {
        public int[,] Grid = { { 1, 2, 3 }, { 4, 5, 6 } };
        public string[,] Names = { { "a", "b" }, { "c", "d" } };
        public DateTime Utc = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        public DateTime Local = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Local);
        public DateTime Unspecified = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);
        public HashSet<int> Set = [1, 2, 3, 4, 5];

        public Specimen()
        {
            Set.Remove(2);
            Set.Remove(4);
        }
    }

    /// <summary>Kept alive only as the value of a ConditionalWeakTable entry.</summary>
    public sealed class AttachedValue
    {
        public long Payload = 42;
    }

    /// <summary>Kept alive only by a ref local that points inside it.</summary>
    public sealed class InteriorOwner
    {
        public long Payload = 42;
    }

    public static class Keeper
    {
        private static readonly Specimen s_specimen = new();

        // Different texts of one length with the same long opening: not duplicates.
        private static readonly string[] s_messages = Enumerable.Range(0, 30_000)
            .Select(i => new string('=', 300) + i.ToString("D8", System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        private static readonly object s_key = new();
        private static readonly ConditionalWeakTable<object, AttachedValue> s_attached = [];

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Attach() => s_attached.Add(s_key, new AttachedValue());

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ref long PointInside() => ref new InteriorOwner().Payload;

        public static void HoldInterior(ManualResetEventSlim ready)
        {
            ref var payload = ref PointInside();
            ready.Set();
            Thread.Sleep(Timeout.Infinite);
            payload++;
            GC.KeepAlive(s_specimen);
            GC.KeepAlive(s_messages);
        }
    }
}

namespace Contoso.Scenarios
{
    public static class InspectorScenario
    {
        public static Task RunAsync()
        {
            Inspector.Keeper.Attach();
            using var ready = new ManualResetEventSlim();
            new Thread(() => Inspector.Keeper.HoldInterior(ready)) { IsBackground = true, Name = "InteriorHolder" }.Start();
            ready.Wait();
            return ScenarioCatalog.ReadyAndParkAsync();
        }
    }
}
