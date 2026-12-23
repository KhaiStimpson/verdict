using System.Globalization;
using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// Event-handler leaks: one event (a multicast delegate) with hundreds or thousands of
/// subscribers. The event keeps every subscriber alive, so objects that subscribe and never
/// unsubscribe pile up for as long as the publisher lives.
/// </summary>
public sealed class EventHandlerLeakAnalyzer : IFindingAnalyzer
{
    private const int MinHandlers = 500;
    private const int WarnHandlers = 2000;
    private const int SampledHandlers = 256;

    public string Name => "event-handlers";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Explorer is not { } explorer)
        {
            yield break;
        }

        HeapIndex index = explorer.Index;
        bool[] isDelegate = index.Types.Select(IsDelegateType).ToArray();
        if (!isDelegate.Any(d => d))
        {
            yield break;
        }

        ClrHeap clr = context.Runtime.Heap;
        List<(ulong Address, int Handlers, ClrObject List)> events = new();
        for (int i = 0; i < index.Count; i++)
        {
            // Every += builds a new delegate; the ones it replaced are garbage sharing the same subscribers.
            if (!isDelegate[index.TypeIds[i]] || !index.IsLive(i))
            {
                continue;
            }

            // _invocationCount means other things on single-target delegates (it can hold a
            // pointer), so only trust it next to an invocation list at least that long.
            ClrObject obj = clr.GetObject(index.Addresses[i], index.Types[index.TypeIds[i]]);
            if (!obj.TryReadField<nint>("_invocationCount", out nint count) || count < MinHandlers || count > int.MaxValue
                || !obj.TryReadObjectField("_invocationList", out ClrObject list) || !list.IsValid || !list.IsArray || list.AsArray().Length < count)
            {
                continue;
            }

            events.Add((obj.Address, (int)count, list));
        }

        foreach ((ulong address, int handlers, ClrObject list) in events.GroupBy(e => e.List.Address).Select(g => g.First()).OrderByDescending(e => e.Handlers).Take(3))
        {
            Dictionary<string, int> methods = new();
            Dictionary<string, int> targetTypes = new();
            ulong sampleTarget = 0;
            ClrArray array = list.AsArray();
            for (int i = 0; i < Math.Min(handlers, SampledHandlers); i++)
            {
                ClrObject handler = array.GetObjectValue(i);
                if (!handler.IsValid || !handler.IsDelegate)
                {
                    continue;
                }

                if (handler.AsDelegate().GetDelegateTarget()?.Method is { } method)
                {
                    string name = FrameClassifier.DisplayName(method);
                    methods[name] = methods.GetValueOrDefault(name) + 1;
                }

                if (handler.TryReadObjectField("_target", out ClrObject target) && target.IsValid && target.Type?.Name is { } typeName && !target.IsDelegate)
                {
                    targetTypes[typeName] = targetTypes.GetValueOrDefault(typeName) + 1;
                    if (sampleTarget == 0)
                    {
                        sampleTarget = target.Address;
                    }
                }
            }

            string? topMethod = methods.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
            string? topTarget = targetTypes.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
            string? owner = HeapOwner.FieldHolding(explorer, address);
            string what = owner is null ? "one event" : Code(owner);
            Severity severity = handlers >= WarnHandlers ? Severity.Warning : Severity.Info;
            List<EntityRef> evidence = new() { EntityUri.ObjectRef(address, owner ?? "event delegate", $"{Count(handlers)} handlers") };
            if (sampleTarget != 0 && topTarget is not null)
            {
                evidence.Add(EntityUri.ObjectRef(sampleTarget, FrameClassifier.ShortTypeName(topTarget), "one of the subscribers"));
                evidence.Add(EntityUri.TypeRef(topTarget, FrameClassifier.ShortTypeName(topTarget), "subscriber type"));
            }

            yield return new AnalyzerResult(new Finding(
                $"events.subscribers.{owner ?? address.ToString("x", CultureInfo.InvariantCulture)}", Name, severity, Confidence.High,
                $"{Count(handlers)} handlers are subscribed to {what}" + (topMethod is null ? "" : $", mostly {Code(topMethod)}"),
                (topTarget is null ? "" : $"Subscribers are {Code(FrameClassifier.ShortTypeName(topTarget))} objects · ") + "each one is kept alive by the event",
                "An event holds a reference to every subscriber, so a subscriber can't be collected until it unsubscribes or the publisher goes away. Objects that subscribe in their constructor and never unsubscribe pile up, and every time the event is raised all of them run, one after another.",
                [
                    topTarget is null
                        ? "Unsubscribe (`-=`) when a subscriber is finished, typically in `Dispose`."
                        : $"Unsubscribe (`-=`) when a {Code(FrameClassifier.ShortTypeName(topTarget))} is finished, typically in `Dispose`, and make sure it is disposed.",
                    "If subscribers can't know when they are done, use a weak-event pattern, or have one long-lived object subscribe and route to the current ones.",
                    sampleTarget == 0 ? "Open the event delegate and look at its invocation list." : $"Open {Chip(EntityUri.Object(sampleTarget))} to see what each subscriber keeps alive.",
                ],
                [Symptom.HighMemory, Symptom.SlowCpu],
                evidence,
                Scores.For(severity, Confidence.High, Math.Min(1, handlers / 20_000.0))));
        }
    }

    private static bool IsDelegateType(ClrType type)
    {
        for (ClrType? t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.Name == "System.MulticastDelegate")
            {
                return true;
            }
        }

        return false;
    }
}
