using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// HttpClient misuse, read from each client's handler chain rather than from instance counts.
/// A count alone can't tell the bug from healthy code: <c>IHttpClientFactory</c> creates a cheap
/// <c>HttpClient</c> on every <c>CreateClient</c> call and rotates its handlers every two minutes,
/// so a healthy service holds hundreds of clients and handlers, many of them garbage the GC hasn't
/// collected yet. What marks the anti-pattern is a client per call with its own primary handler
/// (so its own connection pool), created outside the factory.
/// <list type="bullet">
/// <item><c>http.client-per-call</c>: many clients, each with a primary handler of its own, not from the factory.</item>
/// <item><c>http.factory-client-captured</c>: factory clients still in use after the factory rotated their
/// handler out, which means something long-lived (a singleton, a static) kept the client.</item>
/// </list>
/// </summary>
public sealed class HttpClientAnalyzer : IFindingAnalyzer
{
    private const int MinPerCall = 50;
    private const int MinCaptured = 3;
    private const string HttpClientType = "System.Net.Http.HttpClient";
    private const string LifetimeHandlerType = "Microsoft.Extensions.Http.LifetimeTrackingHttpMessageHandler";
    private const string ActiveEntryType = "Microsoft.Extensions.Http.ActiveHandlerTrackingEntry";

    public string Name => "http-sockets";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Explorer is not { } explorer)
        {
            yield break;
        }

        HeapIndex index = explorer.Index;
        int clientType = index.Types.FindIndex(t => t.Name == HttpClientType);
        if (clientType < 0)
        {
            yield break;
        }

        ClrHeap heap = context.Runtime.Heap;
        List<(int Index, ulong Primary)> direct = new();
        List<(int Index, ulong Tracker)> factoryLive = new();
        int factoryTotal = 0;
        for (int i = 0; i < index.Count; i++)
        {
            if (index.TypeIds[i] != clientType)
            {
                continue;
            }

            (ulong Primary, ulong Tracker) chain = Chain(heap.GetObject(index.Addresses[i], index.TypeOf(i)));
            if (chain.Tracker != 0)
            {
                factoryTotal++;
                if (index.IsLive(i))
                {
                    factoryLive.Add((i, chain.Tracker));
                }
            }
            else if (chain.Primary != 0)
            {
                direct.Add((i, chain.Primary));
            }
        }

        if (PerCall(context, explorer, direct, factoryTotal) is { } perCall)
        {
            yield return perCall;
        }

        if (Captured(context, explorer, factoryLive) is { } captured)
        {
            yield return captured;
        }
    }

    /// <summary>Many clients outside the factory, each owning its primary handler: one connection pool per client.</summary>
    private static AnalyzerResult? PerCall(AnalysisContext context, ObjectExplorer explorer, List<(int Index, ulong Primary)> direct, int factoryClients)
    {
        HeapIndex index = explorer.Index;

        // Clients that share a handler share its connection pool: that's the recommended way to use
        // HttpClient directly. Only clients alone on their handler are "one pool per client".
        Dictionary<ulong, int> perHandler = direct.GroupBy(c => c.Primary).ToDictionary(g => g.Key, g => g.Count());
        List<(int Index, ulong Primary)> alone = direct.Where(c => perHandler[c.Primary] == 1).ToList();
        if (alone.Count < MinPerCall)
        {
            return null;
        }

        int live = alone.Count(c => index.IsLive(c.Index));
        int garbage = alone.Count - live;
        long sockets = LiveCount(context, "System.Net.Sockets.Socket");
        string? creator = Creator(context.Runtime, explorer, alone.Select(c => c.Index));
        double share = (double)alone.Count / Math.Max(1, direct.Count);
        Confidence confidence = share >= 0.9 ? Confidence.High : Confidence.Medium;
        List<string> why = new() { $"{Count(alone.Count)} clients each have a handler of their own, so none of them share connections" };
        if (index.LivenessKnown)
        {
            why.Add(garbage == 0
                ? $"all {Count(live)} still in use"
                : $"{Count(live)} still referenced, {Count(garbage)} already discarded and waiting for the GC");
        }

        if (sockets > 0)
        {
            why.Add($"{Count(sockets)} live sockets");
        }

        if (factoryClients > 0)
        {
            why.Add($"{Count(factoryClients)} other clients come from `IHttpClientFactory` and are fine");
        }

        bool discarded = index.LivenessKnown && garbage > live;
        return new AnalyzerResult(new Finding(
            "http.client-per-call", "http-sockets", Severity.Warning, confidence,
            $"A new {Code("HttpClient")} per call: {Count(alone.Count)} clients, each with its own handler and connection pool" + (creator is null ? "" : $", created in {Code(creator)}"),
            string.Join(" · ", why),
            "A client with its own handler has its own connection pool, so nothing is reused: every call opens a new TCP (and TLS) connection, and "
            + (discarded
                ? "each disposed client leaves its socket in TIME_WAIT for a few minutes. Under load the machine runs out of outbound ports (\"Only one usage of each socket address is normally permitted\") and calls start failing or timing out."
                : "under load the machine runs out of outbound ports (\"Only one usage of each socket address is normally permitted\") and calls start failing or timing out."),
            [
                creator is null
                    ? "Find where the clients are created: open one and check what references it."
                    : $"In {Code(creator)}, stop creating the client per call: inject it from `IHttpClientFactory` (a typed client), or share one `HttpClient` for the life of the app.",
                "If you share one client, set `SocketsHttpHandler.PooledConnectionLifetime` (for example 2 minutes) so DNS changes are still picked up.",
                "To confirm it, count connections in TIME_WAIT on the machine while it runs (`netstat -ano | find /c \"TIME_WAIT\"`): thousands confirm port exhaustion.",
            ],
            [Symptom.SlowCpu, Symptom.Hang],
            [
                EntityUri.ObjectRef(index.Addresses[alone[0].Index], "HttpClient", $"one of {Count(alone.Count)}"),
                EntityUri.TypeRef(HttpClientType, "HttpClient", $"{Count(alone.Count)} with their own handler"),
            ],
            Scores.For(Severity.Warning, confidence, Math.Min(1, alone.Count / 300.0))));
    }

    /// <summary>
    /// Live factory clients whose handler is no longer one of the factory's active handlers. The
    /// factory swaps handlers every <c>HandlerLifetime</c> (two minutes by default) and only new
    /// clients get the new one, so a client still on an old handler was kept by something
    /// long-lived: typically a typed client injected into a singleton.
    /// </summary>
    private static AnalyzerResult? Captured(AnalysisContext context, ObjectExplorer explorer, List<(int Index, ulong Tracker)> factoryLive)
    {
        HeapIndex index = explorer.Index;
        if (factoryLive.Count == 0 || !index.LivenessKnown)
        {
            return null;
        }

        int activeEntry = index.Types.FindIndex(t => t.Name == ActiveEntryType);
        if (activeEntry < 0)
        {
            return null;
        }

        List<int> stale = new();
        foreach ((int client, ulong tracker) in factoryLive)
        {
            int t = index.IndexOf(tracker);
            if (t < 0)
            {
                continue;
            }

            bool active = false;
            foreach (int r in index.ReferrersOf(t))
            {
                if (index.TypeIds[r] == activeEntry && index.IsLive(r))
                {
                    active = true;
                    break;
                }
            }

            if (!active)
            {
                stale.Add(client);
            }
        }

        if (stale.Count < MinCaptured)
        {
            return null;
        }

        Dictionary<string, int> holders = new();
        foreach (int i in stale.Take(12))
        {
            string? holder = NearestAppHolder(explorer, index.Addresses[i]);
            if (holder is not null)
            {
                holders[holder] = holders.GetValueOrDefault(holder) + 1;
            }
        }

        string? top = holders.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
        return new AnalyzerResult(new Finding(
            "http.factory-client-captured", "http-sockets", Severity.Info, Confidence.Medium,
            $"{Count(stale.Count)} {Code("IHttpClientFactory")} clients outlived their handler" + (top is null ? "" : $", held by {Code(top)}"),
            $"{Count(factoryLive.Count)} live factory clients · {Count(stale.Count)} still use a handler the factory has already rotated out",
            "The factory replaces each named or typed client's handler every `HandlerLifetime` (two minutes by default), so connections are recycled and DNS changes are picked up. A client created once and kept by something long-lived (a singleton service, a static, a cached object) keeps its old handler and its connections for good. This is a design smell, not usually the cause of a hang or a timeout on its own.",
            [
                top is null
                    ? "Open one of these clients and check its path to a GC root to see what keeps it."
                    : $"Don't keep the client in {Code(top)}: inject `IHttpClientFactory` and call `CreateClient` per operation, or register the service that holds it as transient or scoped.",
                "If the client must live for the whole process, use one with `SocketsHttpHandler.PooledConnectionLifetime` set instead of a factory client.",
            ],
            [Symptom.Hang],
            [EntityUri.ObjectRef(index.Addresses[stale[0]], "HttpClient", $"one of {Count(stale.Count)} on an old handler")],
            Scores.For(Severity.Info, Confidence.Medium, Math.Min(1, stale.Count / 50.0))));
    }

    /// <summary>
    /// Follows a client's handler chain (<c>HttpMessageInvoker._handler</c>, then each
    /// <c>DelegatingHandler._innerHandler</c>) to the primary handler that owns the connection
    /// pool, noting the factory's lifetime-tracking handler if the chain passes through one.
    /// </summary>
    internal static (ulong Primary, ulong Tracker) Chain(ClrObject client)
    {
        ulong tracker = 0;
        ulong primary = 0;
        if (!client.TryReadObjectField("_handler", out ClrObject handler))
        {
            return (0, 0);
        }

        for (int depth = 0; depth < 24 && handler.IsValid && !handler.IsNull; depth++)
        {
            string name = handler.Type?.Name ?? "";
            if (name == LifetimeHandlerType)
            {
                tracker = handler.Address;
            }

            primary = handler.Address;
            if (handler.Type?.GetFieldByName("_innerHandler") is not null && handler.TryReadObjectField("_innerHandler", out ClrObject inner) && !inner.IsNull)
            {
                handler = inner;
                continue;
            }

            // HttpClientHandler wraps the SocketsHttpHandler that holds the pool.
            foreach (string field in (string[])["_underlyingHandler", "_socketsHttpHandler"])
            {
                if (handler.Type?.GetFieldByName(field) is not null && handler.TryReadObjectField(field, out ClrObject sockets) && !sockets.IsNull)
                {
                    primary = sockets.Address;
                    break;
                }
            }

            break;
        }

        return (primary, tracker);
    }

    /// <summary>
    /// The closest application type on the object's shortest path to a GC root ("QuoteDirectory._clients"),
    /// looking past the collections and framework objects in between; the root's static field if there is none.
    /// </summary>
    private static string? NearestAppHolder(ObjectExplorer explorer, ulong address)
    {
        RootPath? path = explorer.FindRoots(new RootsQuery(address, RootPathMode.Shortest), CancellationToken.None).Paths.FirstOrDefault();
        if (path is null)
        {
            return null;
        }

        // Steps run from the root down to the object itself.
        for (int s = path.Steps.Count - 2; s >= 0; s--)
        {
            RootPathStep step = path.Steps[s];
            if (FrameClassifier.IsAppType(step.TypeName, null) && !step.TypeName.Contains("<>c", StringComparison.Ordinal) && !step.TypeName.Contains(">d__", StringComparison.Ordinal))
            {
                string type = FrameClassifier.ShortTypeName(step.TypeName);
                return step.Via is { Length: > 0 } via && !via.StartsWith('[') ? $"{type}.{Locks.LockModelBuilder.CleanFieldName(via)}" : type;
            }
        }

        return path.Root.Kind == RootKind.Static ? path.Root.Label.Replace("static ", "") : null;
    }

    private static long LiveCount(AnalysisContext context, string typeName) =>
        context.Heap?.Types.Where(t => t.Name == typeName).Sum(t => t.Live) ?? 0;

    /// <summary>The app method most of <paramref name="instances"/> are held by: an async method's state machine or an app object's field.</summary>
    internal static string? Creator(ClrRuntime runtime, ObjectExplorer explorer, IEnumerable<int> instances)
    {
        HeapIndex index = explorer.Index;
        Dictionary<string, int> votes = new();
        foreach (int i in instances.Take(40))
        {
            foreach (int s in index.ReferrersOf(i))
            {
                ClrType t = index.TypeOf(s);
                string? name = null;
                if (t.Name?.Contains("StateMachineBox<", StringComparison.Ordinal) == true)
                {
                    ClrObject box = runtime.Heap.GetObject(index.Addresses[s]);
                    ClrType? sm = AsyncStackWalker.StateMachineType(box);
                    if (sm is not null && FrameClassifier.IsAppType(sm.Name, sm.Module))
                    {
                        name = AsyncStackWalker.MethodOf(box);
                    }
                }
                else if (FrameClassifier.IsAppType(t.Name, t.Module))
                {
                    // A Debug-build async state machine is a class nested in its method's type.
                    name = System.Text.RegularExpressions.Regex.IsMatch(t.Name ?? "", @"\+<.+>d(__\d+)?$")
                        ? FrameClassifier.AsyncMethodName(t.Name!)
                        : FrameClassifier.ShortTypeName(t.Name);
                }

                if (name is not null)
                {
                    votes[name] = votes.GetValueOrDefault(name) + 1;
                }
            }
        }

        return votes.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
    }
}
