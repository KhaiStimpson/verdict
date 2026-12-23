using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>Timer leaks: thousands of System.Threading timers registered, grouped by the method they'll call.</summary>
public sealed class TimerLeakAnalyzer : IFindingAnalyzer
{
    private const int MinTimers = 1000;

    public string Name => "timers";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Explorer is not { } explorer)
        {
            yield break;
        }

        HeapIndex index = explorer.Index;
        int timerType = index.Types.FindIndex(t => t.Name == "System.Threading.TimerQueueTimer");
        if (timerType < 0)
        {
            yield break;
        }

        Dictionary<string, (int Count, ulong Sample, long DueMs, bool FirstInQueue)> byCallback = new();
        HashSet<string> appCallbacks = new();
        int total = 0;
        for (int i = 0; i < index.Count; i++)
        {
            if (index.TypeIds[i] != timerType)
            {
                continue;
            }

            ClrObject timer = context.Runtime.Heap.GetObject(index.Addresses[i]);
            if (!index.IsLive(i) || (timer.TryReadField<bool>("_canceled", out bool canceled) && canceled))
            {
                continue;
            }

            total++;
            string callback = "?";
            if (timer.TryReadObjectField("_timerCallback", out ClrObject cb) && cb.IsDelegate)
            {
                ClrMethod? method = cb.AsDelegate().GetDelegateTarget()?.Method;
                if (method is not null)
                {
                    callback = FrameClassifier.DisplayName(method);
                    if (FrameClassifier.IsAppType(method.Type?.Name, method.Type?.Module))
                    {
                        appCallbacks.Add(callback);
                    }
                }
            }

            uint due = timer.TryReadField<uint>("_dueTime", out uint d) ? d : 0;

            // The runtime's queue points straight at the first timer in its list, which hides what the
            // app keeps it in; any other timer's shortest root path goes through the owner.
            bool first = timer.TryReadObjectField("_prev", out ClrObject previous) && previous.IsNull;
            (int Count, ulong Sample, long DueMs, bool FirstInQueue) current = byCallback.GetValueOrDefault(callback, (0, timer.Address, due, first));
            byCallback[callback] = current.FirstInQueue && !first
                ? (current.Count + 1, timer.Address, due, false)
                : current with { Count = current.Count + 1 };
        }

        if (total < MinTimers)
        {
            yield break;
        }

        KeyValuePair<string, (int Count, ulong Sample, long DueMs, bool FirstInQueue)> top = byCallback.OrderByDescending(kv => kv.Value.Count).First();

        // Framework callbacks are timeouts and delays the runtime arms for work in flight
        // (CancelAfter, Task.Delay, WaitAsync, HttpClient's timeout): they scale with load and go
        // away when the work does. Only the app's own timers can pile up.
        bool appOwned = appCallbacks.Contains(top.Key);
        if (!appOwned && byCallback.Where(kv => appCallbacks.Contains(kv.Key)).Sum(kv => kv.Value.Count) < MinTimers)
        {
            yield break;
        }

        if (!appOwned)
        {
            top = byCallback.Where(kv => appCallbacks.Contains(kv.Key)).OrderByDescending(kv => kv.Value.Count).First();
        }

        RootPath? holder = explorer.FindRoots(new RootsQuery(top.Value.Sample, RootPathMode.Shortest), CancellationToken.None).Paths.FirstOrDefault();
        string? owner = holder?.Steps.Select(s => s.TypeName).FirstOrDefault(n => FrameClassifier.IsAppType(n, null) && !n.Contains("<>c", StringComparison.Ordinal));
        yield return new AnalyzerResult(new Finding(
            "timers.leak", Name, Severity.Warning, Confidence.High,
            $"{Count(top.Value.Count)} timers waiting to call {Code(top.Key)}" + (owner is null ? "" : $", kept by {Code(FrameClassifier.ShortTypeName(owner))}"),
            $"{Count(total)} timers registered in total" + (top.Value.DueMs > 0 && top.Value.DueMs != uint.MaxValue ? $" · each due {TimeSpan.FromMilliseconds(top.Value.DueMs).ToString("g", System.Globalization.CultureInfo.InvariantCulture)} after it was set" : ""),
            "Each `System.Threading.Timer` stays registered, and keeps its callback, its state and everything they reference alive, until it's disposed. A timer created per session or per request and stored somewhere piles up, and so does everything it captures. One dump shows how many there are now; a second one later shows whether the number keeps growing.",
            [
                owner is null ? "Dispose timers you no longer need." : $"Dispose (and remove) the timer when its entry goes away in {Code(FrameClassifier.ShortTypeName(owner))}.",
                "Use one timer that sweeps all entries instead of one timer per entry.",
                "For cache expiry, `MemoryCache` with an expiration does this without a timer per item.",
            ],
            [Symptom.HighMemory, Symptom.SlowCpu],
            [EntityUri.ObjectRef(top.Value.Sample, "TimerQueueTimer", $"one of {Count(top.Value.Count)}"), EntityUri.TypeRef("System.Threading.TimerQueueTimer", "TimerQueueTimer", $"{Count(total)} instances")],
            Scores.For(Severity.Warning, Confidence.High, Math.Min(1, total / 20_000.0))));
    }
}
