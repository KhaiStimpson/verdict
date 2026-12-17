# Accuracy: why verdicts were red herrings, and the plan

Users kept getting a headline finding that a follow-up with Claude showed to be a false
positive. The typical case: an ASP.NET Core service with intermittent timeouts, dumped while
idle, and the tool leading with "a new HttpClient per call" because it counted 222 `HttpClient`
objects. They were `IHttpClientFactory` typed clients plus garbage left by the factory's
two-minute handler rotation.

A review of every analyzer, the verdict, the MCP output and the test corpus found the problem
was systemic, not one bad analyzer.

## Root causes

1. **Garbage was counted as live.** Heap counts included every object not yet collected. A
   service between gen 2 collections can be mostly garbage: disposed clients, caught exceptions,
   formatted strings.
2. **Nothing asked what the process was doing.** A dump is one moment. If nothing was in flight,
   it can't explain a timeout that happens at other times. The verdict never said so. Worse,
   "requests in flight" counted threads only, and in async ASP.NET Core a request awaiting I/O
   has no thread.
3. **Counts stood in for causes.** Several analyzers raise a Warning from an instance count alone
   (HttpClient ≥ 50, timers ≥ 1,000, pinned ≥ 1,000, strong handles ≥ 10,000, finalizable ≥ 10,000)
   without checking what owns the objects.
4. **Every library was "app code".** Only `System.*`/`Microsoft.*` counted as framework, so
   Serilog, Polly, StackExchange.Redis, Npgsql, Hangfire and similar libraries looked like the
   user's code. Their threads, parked by design, looked stuck, and findings pointed into their
   internals.
5. **The headline was a severity sort.** `Scores.For` puts any Warning above any Info,
   whatever its confidence. Confidence is hard-coded per analyzer, not derived from evidence.
6. **No false-positive corpus.** Every DumpGen scenario is a bug, and the only healthy-scenario
   test used the deadlock dump.

## Done on this branch

| Change | Where |
|---|---|
| Reachability mark. A forward mark from the GC roots (stacks, strong and pinned handles, statics, and dependent handles to a fixpoint; pinned and frozen heaps seeded conservatively) gives `HeapIndex.IsLive`, live counts per type and `HeapModel.LiveBytes`. It reuses the reference pass's edges, so there is no second heap walk. | `Heap/HeapIndex.cs`, `Heap/HeapWalker.cs`, `DumpIndex.cs` |
| HttpClient analyzer rewritten from handler chains. A client counts toward "per call" only if it owns its primary handler and isn't from the factory. A new Info finding reports factory clients that outlived their handler rotation (kept by a singleton), naming the holder. | `Findings/HttpClientAnalyzer.cs` |
| In-flight census from live heap objects: Kestrel requests by `_requestProcessingStatus`, outbound `HttpConnection`/`Http2Stream` calls, and abandoned requests (unreachable mid-request connections that can never finish). | `Threads/InFlightCensus.cs` |
| Capture state (Idle / Busy / Stalled / CpuBound / Crashing). An idle server leads the verdict with "The process was idle when this dump was taken", says what a single dump can't show, and offers the top non-critical finding only as "worth a look". Crash and memory findings still lead. | `Findings/CaptureState.cs`, `Findings/VerdictSynthesizer.cs` |
| The requests vital counts async requests awaiting I/O, not only requests on threads. | `Findings/VitalsBuilder.cs` |
| Live-only counts for the exception storm, duplicate strings, event subscribers (deduplicated by invocation list) and timers. Framework timers (`CancelAfter`, `Task.Delay`, HttpClient timeouts) no longer raise the timer finding. The pinned-object warning counts only pins in the compacting generations, and async-pinned I/O is ignored. | `Findings/HeapAnalyzers.cs`, `Findings/ResourceAnalyzers.cs` |
| ~80 well-known third-party libraries classified as framework, not app. | `Frames/FrameClassifier.cs` |
| MCP instructions tell Claude that findings are heuristics from one snapshot, to be checked against the vitals and confirmed. | `Mcp/DumpTools.cs` |
| False-positive corpus: `idle-factory` (an idle ASP.NET Core app with 40 factory clients rotated every second, hundreds of discarded clients and handlers, a singleton keeping 4 clients, and a parked telemetry thread) and `after-burst` (40k caught exceptions, 300k strings and 5k event subscribers, all unreachable). Both must raise nothing above Info. Every golden now records its capture state. | `DumpGen/Scenarios/HealthyScenarios.cs`, `Tests/AnalyzerPackTests.cs` |

All 20 existing bug scenarios still lead with their own analyzer at the same severity.

## Roadmap, in priority order

### P1: Remaining false positives that can headline

- **Crash wording on non-crash dumps** (`ExceptionsAnalyzer`, `CrashCauseAnalyzer`).
  - "Exactly one thread has `ExceptionDispatching`" becomes a Critical "The process was crashing". That test is set by any `[HelperMethodFrame]` plus a stale last-thrown-object handle.
  - First-chance dumps (procdump `-e 1`) carry an exception stream and read as "crashed".
  - Fix: require an EH frame or an unhandled-exception path, and check the exception code. Exclude `0xC000013A` (Ctrl-C) and breakpoints. Otherwise say "the dump was written while thread N was throwing X", at Warning.
- **In-flight exceptions** use the same stale handle. Skip idle pool threads and the `OperationCanceledException` family, and require an EH frame.
- **Native waits read as Running** (`ThreadModel.ClassifyWait`).
  - Threads in P/Invoke (`[InlinedCallFrame]` near the top) default to Running. Examples are SqlClient `ReadSyncOverAsync` / SNI, `ReadFile`/`WriteFile` and console writes.
  - This also hides starvation, because its "≥75% waiting" test fails.
  - Fix: add a Native/IO wait kind labelled "Waiting · SQL Server", "file or console I/O".
- **Hot threads** (`HotThreadAnalyzer`). A pool worker's CPU total covers every work item it ever ran, so on a long-running service any worker caught in app code looks hot.
  - Fix: apply the lifetime-share test to non-pool threads only. For pool threads, require a pattern (regex, dictionary, spin) on ≥ 3 threads, or process-level CPU from the MiscInfo stream.
  - Drop the "share = 1 when creation time is unknown" fallback.
- **Sync-over-async** (`SyncOverAsyncAnalyzer`).
  - Require a blocking primitive above `GetResult` and exclude threads that are dispatching an exception.
  - Count only pool/request threads toward Warning, with n ≥ max(5, 25% of workers) or a non-empty queue.
  - Dedicated threads become Info.
- **Async locks** (`AsyncLockAnalyzer`).
  - Skip `SemaphoreSlim`s with no maximum: they are signals, as in the BackgroundTaskQueue pattern.
  - "Re-entrant" needs `maxCount == 1` and the same state-machine instance.
  - The orphaned-TCS check should recognise TCS subclasses (StackExchange.Redis `TaskResultBox<T>`), treat "no source found" as unknown, and use the reachability mark instead of an 8-path sample.
- **Contention** (`ContentionAnalyzer`). A running owner of a briefly held lock is not a convoy. Warn only when the owner itself waits while holding it, or the waiters are a large share of busy workers.
- **Thread-pool starvation**. Use `runtime.ThreadPool` (idle workers = 0, total > min) and require queued ≥ workers. On .NET Framework, idle workers have no managed frames, so "all busy" always holds today.
- **Heap dominance**.
  - Subtract `ArrayPool`, Kestrel `PinnedBlockMemoryPool` and POH buffers from `Byte[]`/`String` shares, and measure against live bytes.
  - Set confidence to Medium, and require a high-memory signal before raising above Info.
- **Finalizer**.
  - Critical only when a `Finalize`/`Dispose(false)` frame waits on a lock, COM or I/O.
  - A large queue alone is Info, excluding `WeakReference` and `DynamicResolver`.
- **GC strong handles**: Info unless the top type is the app's. Drop the "only grows" claim, which one dump can't show.
- **LOH**. Free LOH space is reused through the free list, so it isn't fragmentation by itself. Compare gap sizes with typical allocation sizes before using the word.
- **Dynamic assemblies**. Report `XmlSerializer` only when one type has ≥ 10 copies, and exclude collectible modules.
- **Deadlock wanted-lock guess**. Don't fall back to "any held lock rooted on the stack" (`LockModel.cs`). A timed `TryEnter` cycle is a lock-order inversion that will time out, not a permanent deadlock.

### P2: Detect the causes users actually have

Ranked by value for cost. The census and capture state on this branch are the foundation.

1. **Outbound HTTP calls in flight, by host.**
   - Read `HttpConnection._currentRequest` (with `_pool._originAuthority`), `Http2Stream._request`, and the pool queues: `_http11RequestQueue`, `_maxHttp11Connections` and the associated/pending counts.
   - Report three cases: a slow downstream (N calls to one host), `MaxConnectionsPerServer` reached with requests queued, and the HTTP/2 100-stream limit.
   - Link each call to the app method through the async continuation chain.
   - Read elapsed time from the timeout CTS timer, or from an `HttpRequestOut` `Activity` start time.
   - This is the finding the reported case needed.
2. **SQL commands executing.** Sync calls show `*ReadSyncOverAsync*` frames; async calls show a `SqlCommand` held by a pending EF/ADO box. Report command text, timeout and elapsed time (`TdsParserStateObject._timeoutTime`), and link to pool-exhaustion findings. `FakeSqlServer` makes the fixture cheap.
3. **Abandoned requests.** The census already counts them (Kestrel holds connections weakly, so a request awaiting something that can never complete is unreachable). Turn that into a finding naming the route and the leaf await: "can never finish; the client times out".
4. **Request ages.** Hosting `Activity` (`HttpRequestIn`) start time against the capture time: "42 in flight, oldest 47 s".
5. **Logging that blocks requests.** Console logger queue full (`ConsoleLoggerProcessor.EnqueueMessage` → `Monitor.Wait`), Serilog sink lock convoys, NLog `Block` overflow.
6. **Thread-pool queue contents.** Group queued work items by target method, and flag a backlog while workers are running rather than waiting (missed today).
7. **StackExchange.Redis.** Sync `ExecuteSyncImpl` waits, pending `TaskResultBox` awaits, and `_writtenAwaitingResponse`. Cheapest first step: parse `RedisTimeoutException` messages on the heap (`qs:`, `in:`, `WORKER: Busy=…,Min=…`).
8. **MemoryCache without `SizeLimit`** and EF change-tracker bloat, for high memory.

### P3: Verdict and output

- **Expose capture state in the contract.** Add `CaptureState` to `Diagnosis`, bump the schema, run `npm run gen:types`, and show it in the UI. Add a `CAPTURE STATE` section to MCP `get_diagnosis`. Today it shows only through the verdict text and the requests vital.
- **Finding kind**: Observed state / Pattern / Accumulation.
  - A pattern (duplicate strings, timers, handlers, per-call clients) shouldn't headline as "the problem" when nothing is stuck.
  - An accumulation leads only with the high-memory symptom or a large live heap.
- **Score from evidence.** Have analyzers return named corroborating checks, derive confidence from them, and make confidence multiply the score rather than add to it, so a Low-confidence Warning loses to a well-supported Info.
- **Symptom up front.** Ask "what did you see?" before or with the verdict, store it in the workspace, and pass it to synthesis, not only to client-side sorting. The MCP `symptom` parameter should change the verdict too.
- **Per-finding "How to verify" and "False positive if" text**, printed by MCP, so Claude can confirm or reject a finding in one or two tool calls.
- **Reachable vs garbage columns** in `list_heap_types`, the Memory view and large objects. A `get_http_clients` MCP tool (factory entries, handlers, pools and connections per authority) and a `get_sockets` tool, noting that OS TCP states aren't in a dump.

### P4: Classification and naming

- **A proper App / Library / Framework split.** Today known libraries are folded into Framework by a prefix list. Better: app = modules sharing the entry assembly's root namespace, plus a user setting. Holder and owner logic should prefer App holders and label library ones ("held by Npgsql's pool").
- **Object naming** (`ObjectDescriber`).
  - Don't name objects by `TraceId`/`SpanId`/`ConnectionId`.
  - Require two plausible bytes before calling a buffer JSON/XML, and the full `FF D8 FF` JPEG signature.
  - Say "pooled buffer (last contents look like JSON)" for ArrayPool/Kestrel buffers.
- **Owner-aware identities**: render as "PDF document (in ReportCache "Q3")" so a borrowed key isn't read as the object's own.
- **Version coverage.** Fixtures target .NET 10 only. Field names used by the census, the factory checks and the P2 detectors should be confirmed on .NET 6, 8 and 9 dumps.

### Corpus to add

- `busy-healthy`: 50 concurrent requests doing short awaits against a singleton client. Expect Busy, nothing above Info.
- `idle-web-leak`: an idle Kestrel app with keep-alive connections, a WebSocket and a static cache that leaks. Expect the memory finding to keep the lead, with the idle note.
- `appinsights-idle`: 40 parked library threads, to exercise the thread-count threshold.
- Run each healthy scenario with and without `symptom=hang`, so a symptom can't promote a pattern to the headline.
