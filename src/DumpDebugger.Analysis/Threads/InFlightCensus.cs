using DumpDebugger.Analysis.Heap;
using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Threads;

/// <summary>
/// Work in flight, read from live heap objects rather than from threads. In an async ASP.NET Core
/// app a request awaiting I/O has no thread, so "no request on any thread" doesn't mean idle; the
/// request's Kestrel connection or stream still says the app is processing it.
/// </summary>
/// <param name="Requests">Inbound requests the app is processing (Kestrel), or null when the dump has no Kestrel state to read.</param>
/// <param name="LongLived">Upgraded connections (WebSockets, SignalR): open for good, not work in progress.</param>
/// <param name="Routes">The routes of the requests in flight, for the busiest-requests list.</param>
/// <param name="OutboundHttp">HttpClient requests sent and waiting for a response, or null when there is no HttpClient state.</param>
/// <param name="IsServer">The process hosts Kestrel (or ASP.NET on IIS), so "idle" is meaningful.</param>
/// <param name="Abandoned">
/// Of <paramref name="Requests"/>, those whose connection nothing references any more while the app
/// still owns the request. Kestrel tracks connections through weak references, so a request whose
/// async chain waits on something that can never complete (a lost TaskCompletionSource, an infinite
/// delay) becomes unreachable: it will never finish, and its client waits until it times out.
/// </param>
public sealed record InFlightCensus(int? Requests, int LongLived, IReadOnlyList<string> Routes, int? OutboundHttp, bool IsServer, int Abandoned = 0)
{
    public static readonly InFlightCensus None = new(null, 0, [], null, false);
}

public static class InFlightCensusReader
{
    // Kestrel's RequestProcessingStatus: RequestPending, ParsingRequestLine, ParsingHeaders,
    // AppStarted, HeadersCommitted, HeadersFlushed, ResponseCompleted. The app owns the request
    // from AppStarted until the response completes; before that it's an idle keep-alive connection.
    private const int AppStarted = 3;
    private const int ResponseCompleted = 6;

    public static InFlightCensus Read(ClrRuntime runtime, HeapIndex index, CancellationToken ct)
    {
        var kestrel = new bool[index.Types.Count];
        var http1 = new bool[index.Types.Count];
        var http2Stream = new bool[index.Types.Count];
        var isServer = false;
        for (var t = 0; t < index.Types.Count; t++)
        {
            var name = index.Types[t].Name ?? "";
            if (name.StartsWith("Microsoft.AspNetCore.Server.Kestrel", StringComparison.Ordinal) || name.StartsWith("Microsoft.AspNetCore.Server.IIS", StringComparison.Ordinal)
                || name == "System.Web.HttpRuntime")
            {
                isServer = true;
            }

            kestrel[t] = name.StartsWith("Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http", StringComparison.Ordinal)
                         && (name.Contains("Http1Connection", StringComparison.Ordinal) || name.Contains("Http2Stream", StringComparison.Ordinal) || name.Contains("Http3Stream", StringComparison.Ordinal))
                         && index.Types[t].GetFieldByName("_requestProcessingStatus") is not null;
            http1[t] = name == "System.Net.Http.HttpConnection";
            http2Stream[t] = name == "System.Net.Http.Http2Connection+Http2Stream";
        }

        var heap = runtime.Heap;
        int? requests = kestrel.Any(k => k) ? 0 : null;
        int? outbound = http1.Any(h => h) || http2Stream.Any(h => h) ? 0 : null;
        var longLived = 0;
        var abandoned = 0;
        var routes = new List<string>();
        for (var i = 0; i < index.Count; i++)
        {
            if ((i & 0xffff) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var tid = index.TypeIds[i];
            if (!(kestrel[tid] || http1[tid] || http2Stream[tid]) || (!kestrel[tid] && !index.IsLive(i)))
            {
                continue;
            }

            var obj = heap.GetObject(index.Addresses[i], index.Types[tid]);
            if (kestrel[tid])
            {
                if (!obj.TryReadField<int>("_requestProcessingStatus", out var status) || status < AppStarted || status >= ResponseCompleted)
                {
                    continue;
                }

                if (obj.Type?.GetFieldByName("<IsUpgraded>k__BackingField") is not null && obj.TryReadField<bool>("<IsUpgraded>k__BackingField", out var upgraded) && upgraded)
                {
                    longLived++;
                    continue;
                }

                requests++;
                if (!index.IsLive(i))
                {
                    abandoned++;
                }

                if (routes.Count < 2_000 && RequestContextReader.FromObject(obj, 0) is { } ctx)
                {
                    routes.Add(ctx.Route);
                }
            }
            else if (http1[tid])
            {
                if (obj.TryReadObjectField("_currentRequest", out var request) && !request.IsNull)
                {
                    outbound++;
                }
            }
            else if (obj.TryReadObjectField("_request", out var request) && !request.IsNull)
            {
                outbound++;
            }
        }

        return new InFlightCensus(requests, longLived, routes, outbound, isServer, abandoned);
    }
}
