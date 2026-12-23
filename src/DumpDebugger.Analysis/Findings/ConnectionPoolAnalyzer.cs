using System.Globalization;
using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Heap;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;
using static DumpDebugger.Analysis.Findings.Text;

namespace DumpDebugger.Analysis.Findings;

/// <summary>
/// ADO.NET connection-pool exhaustion: every connection a pool may open is checked out, and
/// callers wait in <c>Open()</c> for one to come back. Read from the pool itself (SqlClient's
/// <c>DbConnectionPool</c>, or <c>WaitHandleDbConnectionPool</c> in Microsoft.Data.SqlClient 6):
/// its size and limit, the threads and async opens waiting, and for each checked-out connection
/// who holds it (a thread, a suspended async method, a field) or that nothing does (a leak).
/// </summary>
public sealed class ConnectionPoolAnalyzer : IFindingAnalyzer
{
    private const int MaxConnections = 2_000;

    public string Name => "connection-pool";

    public AnalyzerStage Stage => AnalyzerStage.Heap;

    public IEnumerable<AnalyzerResult> Analyze(AnalysisContext context)
    {
        if (context.Explorer is not { } explorer)
        {
            yield break;
        }

        HeapIndex index = explorer.Index;
        HashSet<int> poolTypes = new();
        for (int t = 0; t < index.Types.Count; t++)
        {
            ClrType type = index.Types[t];
            if (type.Name?.EndsWith("DbConnectionPool", StringComparison.Ordinal) == true && type.GetFieldByName("_totalObjects") is not null)
            {
                poolTypes.Add(t);
            }
        }

        if (poolTypes.Count == 0)
        {
            yield break;
        }

        ClrHeap heap = context.Runtime.Heap;
        List<AnalyzerResult> results = new();
        for (int i = 0; i < index.Count; i++)
        {
            if (!poolTypes.Contains(index.TypeIds[i]))
            {
                continue;
            }

            ClrObject pool = heap.GetObject(index.Addresses[i], index.TypeOf(i));
            if (Analyze(context, explorer, pool) is { } result)
            {
                results.Add(result);
            }
        }

        foreach (AnalyzerResult result in results.OrderByDescending(r => r.Finding.Score).Take(3))
        {
            yield return result;
        }
    }

    private AnalyzerResult? Analyze(AnalysisContext context, ObjectExplorer explorer, ClrObject pool)
    {
        if (!pool.TryReadField<int>("_totalObjects", out int total)
            || !pool.TryReadObjectField("_connectionPoolGroupOptions", out ClrObject options) || options.IsNull
            || !options.TryReadField<int>("_maxPoolSize", out int max) || max <= 0)
        {
            return null;
        }

        int blocked = pool.TryReadField<int>("_waitCount", out int w) ? Math.Max(0, w) : 0;
        int pendingAsync = pool.TryReadObjectField("_pendingOpens", out ClrObject pending) && !pending.IsNull
            ? ThreadPoolInspector.ConcurrentQueueCount(pending)
            : 0;
        int? timeoutSeconds = options.TryReadField<int>("_creationTimeout", out int ms) && ms > 0 ? ms / 1000 : (int?)null;

        List<ClrObject> connections = Connections(pool);
        int idle = connections.Count(c => c.TryReadField<int>("_pooledCount", out int pooled) && pooled > 0);
        int inUse = Math.Max(0, total - idle);
        int waiting = blocked + pendingAsync;
        bool full = total >= max && idle == 0;
        if (!full || (waiting == 0 && inUse < 2))
        {
            return null;
        }

        string? target = Target(connections, pool);
        List<ThreadRecord> waiters = context.Threads.Where(IsWaitingForPool).ToList();
        IGrouping<string, ThreadRecord>? topWaiters = waiters.GroupBy(t => t.WhereName ?? t.Where ?? "?").OrderByDescending(g => g.Count()).FirstOrDefault();
        List<(HolderKind Kind, string Label, int Count, EntityRef? Evidence, string? Detail)> holders = connections.Where(c => !(c.TryReadField<int>("_pooledCount", out int pooled) && pooled > 0))
            .Select(c => Holder(context, explorer, c))
            .GroupBy(h => (h.Kind, h.Label))
            .Select(g => (g.Key.Kind, g.Key.Label, Count: g.Count(), g.First().Evidence, Detail: g.Select(h => h.Detail).FirstOrDefault(d => d is not null)))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.Ordinal)
            .ToList();

        int leaked = holders.Where(h => h.Kind == HolderKind.Leaked).Sum(h => h.Count);
        string where = target ?? "the database";
        string waitingText = waiting == 0 ? "" : $" and {Plural(waiting, "caller")} {(waiting == 1 ? "is" : "are")} waiting for one";

        List<string> why = new() { $"`Max Pool Size` {max} · {total} open, {idle} idle" };
        if (blocked > 0)
        {
            why.Add($"{Plural(blocked, "thread")} blocked in `Open()`" + (topWaiters is null ? "" : $", mostly {Code(topWaiters.Key)}"));
        }

        if (pendingAsync > 0)
        {
            why.Add($"{Plural(pendingAsync, "async open")} queued");
        }

        why.AddRange(holders.Take(3).Select(h => h.Kind == HolderKind.Leaked
            ? $"{h.Count} leaked"
            : $"{h.Count} held by {Code(h.Label)}"));

        string meaning = "ADO.NET keeps a pool of open connections per connection string, up to `Max Pool Size` (100 unless the connection string says otherwise). "
                      + "Every one of them is checked out, so `Open()` can't hand out a connection until someone closes theirs, and callers queue. "
                      + (timeoutSeconds is { } s
                          ? $"After the connect timeout ({s} s) each waiter fails with \"Timeout expired. The timeout period elapsed prior to obtaining a connection from the pool\". "
                          : "When the connect timeout runs out each waiter fails with \"Timeout expired… prior to obtaining a connection from the pool\". ")
                      + "The database itself may be idle: the limit is in this process, and the cause is code that keeps connections open too long or never closes them.";

        List<string> steps = new();
        foreach ((HolderKind Kind, string Label, int Count, EntityRef? Evidence, string? Detail) h in holders.Take(3))
        {
            steps.Add(h.Kind switch
            {
                HolderKind.Async => $"{Code(h.Label)} holds {Plural(h.Count, "connection")} while {h.Detail}. Open the connection after that call, or close it before: don't keep a pooled connection across a slow call that doesn't use it.",
                HolderKind.Thread => $"{Code(h.Label)} holds {Plural(h.Count, "connection")} on a running thread{(h.Detail is null ? "" : $" ({h.Detail})")}. Find out why that work isn't finishing.",
                HolderKind.Field => $"{Code(h.Label)} keeps {Plural(h.Count, "open connection")} in a field. Open connections where they're used and dispose them there, instead of storing them.",
                HolderKind.Leaked => $"{Plural(h.Count, "connection")} {(h.Count == 1 ? "was" : "were")} opened and never closed, and nothing references {(h.Count == 1 ? "it" : "them")} any more{(h.Detail is null ? "" : $" (last command: {h.Detail})")}. The pool gets a leaked connection back only after a garbage collection. Wrap every connection in `using`, so an early return or exception still closes it.",
                _ => $"{Plural(h.Count, "connection")} {(h.Count == 1 ? "has" : "have")} no owner the dump can name.",
            });
        }

        steps.Add($"Don't raise `Max Pool Size` to make this go away: it delays the same failure and moves the load to the database.");
        if (leaked == 0)
        {
            steps.Add("Restart the process to recover now, or wait for the holders above to finish.");
        }

        List<EntityRef> evidence = new() { EntityUri.ObjectRef(pool.Address, target is null ? "connection pool" : $"pool: {target}", $"{total} of {max} in use") };
        evidence.AddRange(holders.Where(h => h.Evidence is not null).Take(4).Select(h => h.Evidence!));
        evidence.AddRange(waiters.Take(4).Select(AnalysisContext.ThreadRef));

        Severity severity = waiting > 0 ? Severity.Critical : Severity.Warning;
        Confidence confidence = waiting > 0 ? Confidence.High : Confidence.Medium;
        string title = waiting > 0
            ? $"Connection pool exhausted: all {max} connections to {where} are in use{waitingText}"
            : $"Connection pool for {where} is at its limit: all {max} connections are in use";
        string holderSummary = holders.Count == 0 ? "" : " " + Sentence(JoinAnd(holders.Take(3).Select(h => h.Kind == HolderKind.Leaked
            ? $"{h.Count} {(h.Count == 1 ? "was" : "were")} leaked (never closed)"
            : $"{h.Count} {(h.Count == 1 ? "is" : "are")} held by {Code(h.Label)}").ToList())) + ".";
        return new AnalyzerResult(new Finding(
            $"connection-pool.{Slug(target) ?? pool.Address.ToString("x", CultureInfo.InvariantCulture)}", Name, severity, confidence,
            title,
            string.Join(" · ", why),
            meaning,
            steps,
            [Symptom.Hang, Symptom.SlowCpu],
            evidence,
            Scores.For(severity, confidence, Math.Min(1, (waiting + total) / 100.0))),
            VerdictHeadline: waiting > 0
                ? $"The app is waiting for database connections: all {max} pooled connections to {target ?? "the database"} are taken, and {Plural(waiting, "caller")} {(waiting == 1 ? "is" : "are")} queued for one."
                : $"All {max} pooled connections to {target ?? "the database"} are in use; the next Open() will wait.",
            VerdictBody: $"The connection pool is at `Max Pool Size` ({max}), so `Open()` waits until a connection is closed.{holderSummary}");
    }

    private enum HolderKind
    {
        Async,
        Thread,
        Field,
        Leaked,
        Unknown,
    }

    private sealed record HolderInfo(HolderKind Kind, string Label, string? Detail, EntityRef? Evidence);

    /// <summary>Who keeps a checked-out connection: the <c>SqlConnection</c> that owns it, and whatever keeps that alive.</summary>
    private static HolderInfo Holder(AnalysisContext context, ObjectExplorer explorer, ClrObject inner)
    {
        HeapIndex index = explorer.Index;
        int innerIndex = index.IndexOf(inner.Address);
        if (innerIndex < 0)
        {
            return new HolderInfo(HolderKind.Unknown, "?", null, null);
        }

        // The owning connection is the referrer whose _innerConnection is this one. Referrers include
        // objects nothing roots any more, which is exactly what a leaked connection is.
        ClrObject owner = default;
        foreach (int r in index.ReferrersOf(innerIndex))
        {
            ClrObject candidate = context.Runtime.Heap.GetObject(index.Addresses[r], index.TypeOf(r));
            if (candidate.Type?.GetFieldByName("_innerConnection") is not null
                && candidate.TryReadObjectField("_innerConnection", out ClrObject pointsAt) && pointsAt.Address == inner.Address)
            {
                owner = candidate;
                break;
            }
        }

        if (owner.IsNull && OwnerWasCollected(inner))
        {
            return new HolderInfo(HolderKind.Leaked, "leaked", null, EntityUri.ObjectRef(inner.Address, FrameClassifier.ShortTypeName(inner.Type?.Name), "leaked: open, its owner was garbage-collected"));
        }

        if (owner.IsNull)
        {
            return new HolderInfo(HolderKind.Unknown, "no owner", null, EntityUri.ObjectRef(inner.Address, FrameClassifier.ShortTypeName(inner.Type?.Name)));
        }

        string ownerName = FrameClassifier.ShortTypeName(owner.Type?.Name);
        ThreadRecord? thread = context.Threads.FirstOrDefault(t => t.Roots.Any(root => root.Address == owner.Address) && t.WhereIsApp);
        if (thread is not null)
        {
            return new HolderInfo(HolderKind.Thread, thread.WhereName ?? thread.Where ?? "?", thread.StateLabel, AnalysisContext.ThreadRef(thread));
        }

        if (AsyncHolder(context, index, owner) is { } box)
        {
            string method = AsyncStackWalker.MethodOf(box);
            string awaiting = AsyncStackWalker.DescribeAwaited(box);
            return new HolderInfo(HolderKind.Async, method, $"it is suspended, awaiting {(awaiting.StartsWith("a ", StringComparison.Ordinal) ? awaiting : Code(awaiting))}", EntityUri.ObjectRef(box.Address, method, $"suspended, holds a {ownerName}"));
        }

        RootPathsResult roots = explorer.FindRoots(new RootsQuery(owner.Address, RootPathMode.Shortest), CancellationToken.None);
        if (roots.Unrooted)
        {
            return new HolderInfo(HolderKind.Leaked, "leaked", LastCommand(context, explorer, owner), EntityUri.ObjectRef(owner.Address, ownerName, "leaked: open, unreferenced"));
        }

        if (HeapOwner.FieldHolding(explorer, owner.Address) is { } field)
        {
            return new HolderInfo(HolderKind.Field, field, null, EntityUri.ObjectRef(owner.Address, ownerName, $"held by {field}"));
        }

        return new HolderInfo(HolderKind.Unknown, roots.Paths.FirstOrDefault()?.Root.Label ?? "?", null, EntityUri.ObjectRef(owner.Address, ownerName));
    }

    /// <summary>
    /// Whether the GC has already taken the connection that checked <paramref name="inner"/> out. The
    /// driver's own test for a leak is the same: checked out, with a dead weak reference to its owner.
    /// </summary>
    private static bool OwnerWasCollected(ClrObject inner)
    {
        if (inner.Type?.GetFieldByName("_owningObject") is not { IsObjectReference: true }
            || !inner.TryReadObjectField("_owningObject", out ClrObject weak) || weak.IsNull
            || (inner.TryReadField<bool>("_isInStasis", out bool waitingForTransaction) && waitingForTransaction))
        {
            return false;
        }

        // .NET 8 and later keep flags in the handle's two low bits.
        bool known = weak.TryReadField<nuint>("_taggedHandle", out nuint handle) || weak.TryReadField("m_handle", out handle);
        ulong slot = (ulong)handle & ~3UL;
        return known && slot != 0
            && inner.Type.Heap.Runtime.DataTarget.DataReader.ReadPointer(slot, out ulong target) && target == 0;
    }

    /// <summary>
    /// The suspended application async method whose state machine holds <paramref name="owner"/> in a
    /// local: the box itself in Release builds (the state machine is a struct inside it), or a
    /// state-machine class the box points at in Debug builds.
    /// </summary>
    private static ClrObject? AsyncHolder(AnalysisContext context, HeapIndex index, ClrObject owner)
    {
        int ownerIndex = index.IndexOf(owner.Address);
        if (ownerIndex < 0)
        {
            return null;
        }

        foreach (int r in index.ReferrersOf(ownerIndex))
        {
            string name = index.TypeOf(r).Name ?? "";
            if (IsBox(name))
            {
                ClrObject box = context.Runtime.Heap.GetObject(index.Addresses[r], index.TypeOf(r));
                if (AsyncStackWalker.IsApp(box) && AsyncStackWalker.IsPending(box))
                {
                    return box;
                }
            }
            else if (name.Contains(">d__", StringComparison.Ordinal))
            {
                foreach (int b in index.ReferrersOf(r))
                {
                    if (IsBox(index.TypeOf(b).Name ?? ""))
                    {
                        ClrObject box = context.Runtime.Heap.GetObject(index.Addresses[b], index.TypeOf(b));
                        if (AsyncStackWalker.IsApp(box) && AsyncStackWalker.IsPending(box))
                        {
                            return box;
                        }
                    }
                }
            }
        }

        return null;

        static bool IsBox(string typeName) => typeName.Contains("StateMachineBox<", StringComparison.Ordinal);
    }

    /// <summary>The text of a command that used <paramref name="connection"/>: the best clue to the code that leaked it.</summary>
    private static string? LastCommand(AnalysisContext context, ObjectExplorer explorer, ClrObject connection)
    {
        HeapIndex index = explorer.Index;
        int i = index.IndexOf(connection.Address);
        if (i < 0)
        {
            return null;
        }

        foreach (int r in index.ReferrersOf(i))
        {
            ClrObject command = context.Runtime.Heap.GetObject(index.Addresses[r], index.TypeOf(r));
            if (command.Type?.GetFieldByName("_commandText") is not null && command.ReadStringField("_commandText") is { Length: > 0 } text)
            {
                return Code(Clip(text, 80));
            }
        }

        return null;
    }

    /// <summary>The connections the pool owns (checked out and idle), from its object list.</summary>
    private static List<ClrObject> Connections(ClrObject pool)
    {
        List<ClrObject> list = new();
        if (!pool.TryReadObjectField("_objectList", out ClrObject objects) || objects.IsNull
            || !objects.TryReadObjectField("_items", out ClrObject items) || items.IsNull
            || !objects.TryReadField<int>("_size", out int size))
        {
            return list;
        }

        ClrArray array = items.AsArray();
        for (int i = 0; i < Math.Min(Math.Min(size, array.Length), MaxConnections); i++)
        {
            ClrObject item = array.GetObjectValue(i);
            if (!item.IsNull && item.IsValid)
            {
                list.Add(item);
            }
        }

        return list;
    }

    /// <summary>"Orders on sql01": the database and server, from a pooled connection or the pool's connection string. Never the password.</summary>
    private static string? Target(IReadOnlyList<ClrObject> connections, ClrObject pool)
    {
        foreach (ClrObject c in connections)
        {
            string? server = c.Type?.GetFieldByName("<CurrentDataSource>k__BackingField") is null ? null : c.ReadStringField("<CurrentDataSource>k__BackingField");
            string? database = c.Type?.GetFieldByName("<CurrentDatabase>k__BackingField") is null ? null : c.ReadStringField("<CurrentDatabase>k__BackingField");
            if (server is not null || database is not null)
            {
                return Describe(server, database);
            }
        }

        // No connection to read: parse the pool key's connection string for the server and database only.
        if (pool.TryReadObjectField("_connectionPoolGroup", out ClrObject group) && !group.IsNull
            && group.TryReadObjectField("_poolKey", out ClrObject key) && !key.IsNull
            && key.Type?.GetFieldByName("_connectionString") is not null
            && key.ReadStringField("_connectionString") is { } connectionString)
        {
            string? server = null, database = null;
            foreach (string part in connectionString.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string name = part[..eq].Trim().ToLowerInvariant();
                string value = part[(eq + 1)..].Trim();
                if (name is "server" or "data source" or "address" or "addr" or "network address")
                {
                    server = value;
                }
                else if (name is "database" or "initial catalog")
                {
                    database = value;
                }
            }

            return server is null && database is null ? null : Describe(server, database);
        }

        return null;
    }

    private static string Describe(string? server, string? database)
    {
        if (server is not null)
        {
            // tcp:host,port → host: the port varies more than it informs.
            server = server.Trim();
            int colon = server.IndexOf(':');
            if (colon > 0 && server[..colon] is "tcp" or "np" or "lpc" or "admin")
            {
                server = server[(colon + 1)..];
            }

            int comma = server.IndexOf(',');
            if (comma > 0)
            {
                server = server[..comma];
            }
        }

        return (database, server) switch
        {
            ({ Length: > 0 } d, { Length: > 0 } s) => $"{d} on {s}",
            ({ Length: > 0 } d, _) => d,
            (_, { Length: > 0 } s) => s,
            _ => "the database",
        };
    }

    /// <summary>A caller blocked in <c>Open()</c> waiting for the pool (not the pool's own worker that serves async opens).</summary>
    private static string? Slug(string? s) =>
        s is null ? null : string.Concat(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '-'));

    private static bool IsWaitingForPool(ThreadRecord thread) =>
        thread.Frames.Any(f => (f.FullName ?? f.Display).Contains("DbConnectionPool.TryGetConnection", StringComparison.Ordinal))
        && !thread.Frames.Any(f => (f.FullName ?? f.Display).Contains("DbConnectionPool.WaitForPendingOpen", StringComparison.Ordinal));
}
