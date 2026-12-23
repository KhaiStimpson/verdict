# Changelog

All notable changes to Sagaro Verdict are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.2.1] - 2026-12-24

### Changed

- Numbers in MCP answers read the same whatever the machine's language settings.
- Cached analyses are redone once, because the engine changed.

### Fixed

- **Busy processes.** A dump taken while a thread was allocating could lose thousands of objects, and with them waiting requests and crash messages. They are all counted now.
- **Connection pools.** A connection that was never closed is still reported as leaked after the garbage collector takes it. It used to be listed under "no owner".
- **Diagnosis.** Several threads and objects were read wrongly: waits recognised by part of a method name, garbage kept only by a weak table counted as live, timers' owners sometimes missing, and lock acquisitions placed in the wrong frame. Two findings can no longer share an ID.
- **Object explorer.** Multi-dimensional arrays, local dates, and sets or dictionaries with removed items show their real contents.
- **Compare.** Types with the same name in different assemblies are added up. A dump whose analysis didn't finish is refused instead of compared half-read, and comparing with a file that isn't a dump no longer leaves a folder beside it.
- **Settings and recents.** Settings that can't be read are never overwritten with defaults, and a dump opens even when the recent list can't be saved. The recent list no longer shrinks to one dump when its file is busy.
- **Failed settings changes.** When a theme, reduced motion or MCP server change can't be saved, Settings says so and keeps the previous setting. The theme and motion used to look changed until the next start.
- **Pins and notes.** A note is saved shortly after you stop typing, a dump never shows the previous dump's pins or diagnosis, and pins on names such as `/Orders(all)` show everywhere.
- **Pins in another folder.** When the dump's folder can't be written to, the app says where it saves pins and notes instead, and still shows the ones already there. Opening a dump twice at once no longer switches folders. Pins that earlier versions left in the other folder show again.
- **Failed pins.** When a pin or note can't be saved, the app says so on every screen instead of only on Home. The message stays when you close the dump or open another, and a note's text can be copied from it. A failed save during analysis no longer reads "Analysis failed".
- **Report.** Notes keep their line breaks and punctuation, and a failed copy or save says so.
- **Threads, Locks and Memory.** Clicking a single waiting thread opens it, "Show in graph" finds the entity, the inspector stays closed when you close it, and errors and cut-off lists are shown.
- **Closing a dump.** A worker that Windows refuses to stop no longer keeps the next dump from opening, or the other dumps from closing when the MCP server is turned off. A worker the app never connected to exits by itself. A dump can be moved or deleted as soon as it is closed.

## [0.2.0] - 2026-12-17

### Changed

- **Fewer false alarms.** Heap findings count only objects that are still referenced. Garbage the GC hasn't collected yet (disposed clients, caught exceptions, formatted strings) no longer raises a finding.
- **The verdict says what the process was doing.** When a server was idle at capture, the verdict says so first, and explains that one dump can't show what causes slowdowns or timeouts at other times. Requests in flight now include async requests awaiting I/O, which hold no thread.
- **`HttpClient` per call** is now judged from each client's handler. Clients from `IHttpClientFactory`, and clients that share a handler, no longer count. A new note reports factory clients kept past their handler's rotation, for example by a singleton.
- **Timers, pinned objects and event handlers.** Timeouts the framework arms for work in flight (`CancelAfter`, `Task.Delay`, HttpClient's timeout) no longer raise the timer finding. Pins on the large and pinned object heaps no longer raise the pinned-object warning. Each event is reported once.
- **Third-party libraries** (Serilog, Polly, StackExchange.Redis, Npgsql, Hangfire and about 75 more) are no longer treated as your code, so their threads don't look stuck.

## [0.1.0] - 2026-12-16

The first public release of Sagaro Verdict (formerly Dump Debugger), a Windows app that opens a .NET memory dump and explains why the app hung, crashed or used too much memory.

### Added

- **Download.** A portable ZIP for Windows x64 on GitHub Releases. It is self-contained, so no .NET install is needed; it needs the WebView2 Runtime, which Windows 11 includes.
- **Diagnosis.** A plain-English verdict, vitals and ranked findings, each with a confidence level, an explanation and a suggested next step. Symptom chips (hang, high memory, crash, slow) re-rank the findings toward what you noticed.
- **Analyzers.** Deterministic analyzers, each with authored explanations and a golden test fixture, for:
  - deadlocks, lock convoys, thread-pool starvation, sync-over-async and async locks;
  - async logical stacks, exceptions, crash cause (stack overflow, `Environment.FailFast`, native exceptions) and runaway CPU;
  - finalizer backlog, heap dominance, LOH fragmentation, `HttpClient` per call, timer leaks, duplicate strings, event-handler leaks, pinned objects and GC handles, thread per job, connection-pool exhaustion and assembly leaks.
- **Views.** Threads and locks; a memory and object explorer with GC-root paths; Compare, which diffs two dumps' heaps and findings and lists leak suspects; pins, notes and an incident report export.
- **Navigation.** Threads, locks, objects, types and requests open in an inspector with back and forward, and the command palette (<kbd>Ctrl</kbd>+<kbd>K</kbd>) jumps anywhere. A glossary explains terms in place (<kbd>?</kbd>).
- **Symbols and source.** Symbol folders and source lines: findings show file, line and the surrounding source when the PDBs can be found.
- **Generate a sample.** Home generates a real dump of a chosen problem (deadlock, thread-pool starvation, leaks, crashes and more) with the bundled sample generator.
- **MCP server.** An optional, read-only MCP server the app hosts for AI agents. It is off by default, binds to `127.0.0.1` and requires a bearer token.
- **Runtimes.** .NET Framework 4.8, .NET 6 and .NET 8 or later, in x86 and x64 dumps. DACs are found from the dump, the machine, an app cache or, if you allow it, the Microsoft symbol server.
- **Workspaces.** Opening a dump creates `<dump>.verdict/` next to it with the cached diagnosis, the compare snapshot, pins and notes, so reopening is instant.
- **Licence.** Released under the MIT License. `LICENSE` and `THIRD-PARTY-NOTICES.md` ship in the ZIP.
- **Settings and themes.** Settings (Ctrl+,) and About; dark and light themes; reduced motion; live diagnostics (Ctrl+Shift+D). The UI uses the Gauge design system.

### Changed

- Renamed from Dump Debugger to Sagaro Verdict. Settings and data moved to `%LOCALAPPDATA%\Sagaro\Verdict\`, and on first run the app copies over the MCP and symbol settings from Dump Debugger. Existing `<dump>.dumpdebugger/` workspaces keep working.

[Unreleased]: https://github.com/KhaiStimpson/verdict/compare/v0.2.1...HEAD
[0.2.1]: https://github.com/KhaiStimpson/verdict/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/KhaiStimpson/verdict/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/KhaiStimpson/verdict/releases/tag/v0.1.0
