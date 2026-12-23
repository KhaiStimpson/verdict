# Sagaro Verdict

[![Proudly Vibe Coded - Molten Ember](https://vibecoded.fyi/badges/flat/main/proudly-vibe-coded-molten-ember.svg)](https://vibecoded.fyi/)

**Why did the app hang?** Open a .NET memory dump in Verdict and follow the diagnosis to the threads, locks and requests involved. For a memory leak, pick an object and trace the references that keep it alive.

[Verdict on Sagaro](https://sagaro.stimpson.dev/verdict/) · [Install](#install) · [Findings](#what-it-finds) · [Symbols and source](#symbols-and-source) · [Build options](#run-locally)

![Diagnosis: a plain-English verdict, vitals, and ranked findings for a deadlocked ASP.NET Core app](docs/screenshots/diagnosis-dark.png)

## Install

Verdict runs on Windows 10 or 11 (x64).

1. Download `SagaroVerdict-<version>-win-x64-portable.zip` from the [latest release](https://github.com/KhaiStimpson/verdict/releases/latest).
2. Extract the whole ZIP to a folder of your choice, for example `C:\Tools\SagaroVerdict`. Keep the files together: the app runs its workers and the sample generator from the folders next to it.
3. Run `DumpDebugger.Host.exe` in that folder. To open a dump straight away, pass its path: `DumpDebugger.Host.exe "C:\Dumps\hang.dmp"`.

The download is self-contained, so you don't need .NET installed. It needs the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), which Windows 11 includes; on Windows 10, install it if it's missing. Nothing is installed or registered: to remove Verdict, delete the folder, and `%LOCALAPPDATA%\Sagaro\Verdict` if you don't want to keep your settings.

To build from source instead, see [Run locally](#run-locally). Changes in each version are listed in the [changelog](CHANGELOG.md).

## Try a deadlock

Start Verdict, or build and start it from source by running `./run.ps1` in PowerShell from the repository root (see [Run locally](#run-locally) for what it needs).

1. On **Home**, choose **Generate a sample** and select the deadlock scenario. Verdict generates a real dump locally.
2. In **Diagnosis**, open the deadlock finding. Follow the two requests around the cycle and check which lock each thread owns and which one it needs.
3. Pick a queued thread. Its stack shows where it stopped, while the lock owner tells you where to look for the cause.

To inspect your own dump, open it from **Home**, drop it on the window, or pass its path to the exe or to `./run.ps1`, for example `./run.ps1 "C:\Dumps\hang.dmp"`.

## Reading a diagnosis

Each finding includes a confidence level, an explanation and a suggested next step based on the evidence in the dump.

- **"What were you seeing?"** Hang, high memory, crash or slow: the symptom chips re-rank findings toward what you noticed.
- **Everything is a link.** Threads ◆, locks ▲, objects ●, types and requests are one chip style. Click any of them and it opens in the inspector (with back/forward), or jump anywhere with <kbd>Ctrl</kbd>+<kbd>K</kbd>.
- **Names from your code.** Threads are grouped by their first *application* frame (`InventoryCache.TryReserve(Sku, int)`, not `.InlinedCallFrame`), locks by the field that holds them (`OrderLedger._gate`), requests by route (`POST /api/orders/{id}/notes`), with file, line and the source around it when the PDBs can be found (see [Symbols and source](#symbols-and-source)).
- **Teaches in place.** Jargon like *GC root* or *Large Object Heap* has a dotted underline with a definition, and the glossary is one key away (<kbd>?</kbd>).

## What it finds

Deterministic analyzers with authored explanations, tested against real dumps:

| Analyzer | Finds |
|---|---|
| Deadlocks | Lock cycles with exact wait-for edges, the order each side took its locks, and everything queued behind them |
| Lock convoys | Locks with a queue of waiters, and what the owner is doing meanwhile |
| Thread-pool starvation | Every worker blocked, work items queued (read from the pool's own queues) |
| Sync-over-async | Threads blocked on `.Result` / `.Wait()` / `GetAwaiter().GetResult()` |
| Async logical stacks | Pending `async` operations reconstructed from state machines, grouped by what they await |
| Exceptions | Crashes (unhandled exception), exceptions in flight on threads, exception storms and what keeps them |
| Finalizer backlog | A blocked finalizer thread and the objects piling up behind it |
| Heap dominance | One type owning the heap, named by its largest instances ("mostly 3 PDF documents in ReportCache") |
| LOH fragmentation | Free space trapped between large objects |
| HttpClient per call | Hundreds of clients, handlers and sockets, and the method creating them |
| Timer leaks | Thousands of timers, grouped by the callback they'll run and who holds them |
| Duplicate strings | The same text held in thousands of separate strings, how much it wastes, and the field that holds the copies |
| Event-handler leaks | One event with hundreds or thousands of subscribers, the handler they share, and the publisher keeping them alive |
| Pinned objects and GC handles | Thousands of pinned objects fragmenting the heap, or strong handles that are never freed, and the static that holds them |
| Thread per job | Dozens or hundreds of dedicated threads parked at the same method |
| Connection-pool exhaustion | Every connection a SqlClient pool may open is checked out and callers wait in `Open()`: the pool's limit, who waits, and who holds each connection (a thread, a suspended `async` method, a field) or that nothing does (leaked, with the last command it ran) |
| Async locks | Async operations queued on a `SemaphoreSlim` with no free slot, the method that holds it and awaits it again, and tasks whose `TaskCompletionSource` nothing can complete any more |
| Runaway CPU | Threads that have spent their lives on the CPU (from the per-thread times in the dump), and the usual culprit on top: a backtracking regex with its pattern and input, a corrupted dictionary, a spin-wait |
| Crash cause | Stack overflows named by the methods that recurse (read from raw stack memory when the stack can't be walked), `Environment.FailFast` with its message, native exceptions such as access violations |
| Assembly leaks | Hundreds of assemblies generated at run time (an `XmlSerializer` per call, and what it serializes), and one assembly loaded over and over into load contexts that never unload |

![Thread-pool starvation](docs/screenshots/threadpool-dark.png)

## Views

**Threads**: grouped by stack, request, or flat; state filters; app-first stacks with framework frames folded; holds/waits; objects on the stack. **Async stacks** show operations that aren't on any thread.

![Threads](docs/screenshots/threads-dark.png)

**Locks**: the wait-for graph (React Flow + ELK), cycles in red, queued-behind clusters, and the lock order explained.

![Locks](docs/screenshots/locks-dark.png)

**Memory and Objects**: treemap and type table, the largest objects named by their content and owner, and an object explorer with typed fields, "referenced by", and **why it's alive** (shortest or all paths to a GC root).

![Memory](docs/screenshots/memory-dark.png)
![Objects](docs/screenshots/objects-dark.png)

**Compare**: baseline vs. current from cached snapshots (the baseline is never reopened): type deltas, thread-group deltas, findings that appeared or resolved, and **leak suspects** with a drill-down into the retention path.

![Compare](docs/screenshots/compare-dark.png)

**Report**: pin anything with a note (kept in the dump's workspace sidecar), then export an incident report as Markdown or a self-contained HTML page. The preview is the export.

![Report](docs/screenshots/report-dark.png)

**Home and Analyzing**: drag-drop or browse, recents with their last verdict, a sample generator for every scenario, and named analysis stages instead of a spinner (threads are explorable before the heap walk finishes).

![Home](docs/screenshots/home-dark.png)
![Analyzing a 2 GB dump](docs/screenshots/analyzing-dark.png)

## Symbols and source

Frames in your own code show `File.cs:line` when the module's portable PDB can be read; click it to see the source around that line. A PDB is looked for next to the module, embedded in the module, at the path the build recorded, and then in the folders you add under **Symbols** in the status bar (directly, in symbol-store layout, and in subfolders, so a build output or checkout root can be added as it is). Changes apply to the open dump straight away.

- **Only the matching build is used.** A PDB whose id differs from the one in the module is rejected and shown as *Wrong build*: line numbers from another build would be wrong, which is worse than none. The panel lists each application module and why its PDB was or wasn't used.
- **Source text** comes from the PDB when the build embedded it, from the path the build recorded, or from a **source folder** you add (a checkout matched by the tail of the recorded path). A file that no longer matches the build's checksum is shown with a warning.
- **Portable PDBs only.** Windows (native-format) PDBs are recognised and reported, not read; build with `<DebugType>portable</DebugType>` or `embedded`. Nothing is downloaded: there is no symbol-server or Source Link fetch.

## Let an AI agent investigate (MCP)

Sagaro Verdict can host an [MCP](https://modelcontextprotocol.io) server, so an agent such as Claude Code can analyze dumps through the app: the one you have open (same worker, nothing loaded twice), and others it opens by path.

Click **MCP: off** in the status bar, tick **Run the MCP server**, and copy the configuration the panel shows. For Claude Code that is one command:

```bash
claude mcp add --transport http sagaro-verdict http://127.0.0.1:47600/mcp --header "Authorization: Bearer <token>"
```

Then ask, for example, *"Use sagaro-verdict to find out why this process hung"*.

| Tool | Answers |
|---|---|
| `get_diagnosis` | The verdict, vitals and ranked findings, each with why, what it means, next steps and evidence. The place to start |
| `list_thread_groups`, `get_thread`, `get_async_stacks` | What the threads are doing, one thread's stack and locks, pending async operations |
| `get_wait_graph` | Deadlock cycles and every contended lock with its owner and waiters |
| `get_heap_summary`, `list_heap_types`, `list_instances`, `list_large_objects` | Where the memory is |
| `inspect_object`, `get_referrers`, `why_alive` | One object's fields, what points at it, and the path from a GC root that keeps it alive |
| `compare_dumps` | Baseline vs. current: what grew, leak suspects and the root holding them |
| `list_dumps`, `open_dump`, `close_dump` | The app's dump is `app`; an agent can open up to three more by path without changing what the app shows |

- **Read-only.** Agents can't pin, export reports or generate samples. Dumps they open get the same `<dump>.verdict/` cache as the app's, and don't appear in recents.
- **Off by default, local only.** Nothing listens until you turn it on (the choice is then remembered). The server binds to `127.0.0.1`, requires the bearer token on every request, and rejects anything a web page could send (an `Origin` header or a foreign `Host`). The token is stored encrypted for your Windows user; **Regenerate token** locks out whoever has the old one.
- **Dump contents are data.** Tool output includes strings from the dumped process's memory, which can hold secrets and customer data, and which the server labels as untrusted so an agent reports them without acting on them. Only connect agents you'd let read the dump.
- **DACs.** A dump an agent opens whose runtime has no matching DAC on the machine fails with an explanation. **Allow DAC downloads for dumps agents open** lets those be fetched from the Microsoft symbol server without a prompt.
- The app must be running for the server to be reachable. The port is configurable in the panel if 47600 is taken.

## How it's built

```
web/ (React + TS, Vite)  ── JSON-RPC over postMessage ──  DumpDebugger.Host (WinUI 3 + WebView2)
                                                             ── JSON-RPC over a named pipe ──  Worker x86 / x64
                                                                                                 └─ Analysis (ClrMD) + Core
MCP client (Claude Code, …)  ── Streamable HTTP, 127.0.0.1 + token ──  DumpDebugger.Mcp (inside the Host)
```

- **ClrMD, not WinDbg.** Field values come back typed instead of parsed from text. Supports .NET Framework 4.8, .NET 6 and .NET 8+, x86 and x64. ClrMD must match the dump's bitness, so the host sniffs the minidump header and launches an x86 or x64 worker.
- **DACs are never bundled.** They're resolved from the dump, the machine, an app cache, or (opt-in) the Microsoft symbol server.
- **The worker aggregates and pages.** Nothing ships a raw heap over the bridge: the UI asks for what's on screen. A compact reverse-reference index (built in parallel, ~3 s for a 2 GB / 12M-object heap) makes referrers and root paths near-instant.
- **One contract.** `DumpDebugger.Core`'s RPC catalog drives both the host dispatcher and the generated TypeScript types (`web/src/contracts.gen.ts`).
- **Workspaces.** Opening a dump creates `<dump>.verdict/` next to it (or under `%LOCALAPPDATA%\Sagaro\Verdict` if that folder isn't writable, and the app says so) with the cached diagnosis, the compare snapshot, and your pins and notes. Reopening is instant. Pins and notes are read from both places, so they stay visible when a share becomes read-only or writable again. A dump that already has a `<dump>.dumpdebugger/` folder from before the rename keeps using it.
- **Settings and data.** Settings live in one file, `%LOCALAPPDATA%\Sagaro\Verdict\settings.json` (theme, reduced motion, inspector width, the MCP server and the symbol folders); change them in **Settings** (Ctrl+,). Recents, generated samples, the DAC cache and the WebView2 profile live in the same folder.

## Upgrading from Dump Debugger

Sagaro Verdict is the new name of Dump Debugger. On first run it copies your settings (the MCP server's port, token and options, and your symbol and source folders) into `%LOCALAPPDATA%\Sagaro\Verdict\settings.json`. The theme was kept in the old WebView2 profile, so it carries over only if you ran a build that still used that profile; otherwise it starts at System, which was the old default. Everything else starts fresh: the Home recent list is empty, and generated samples and downloaded DACs are fetched again when needed. Existing `<dump>.dumpdebugger/` workspaces next to your dumps keep working.

The old `%LOCALAPPDATA%\DumpDebugger` folder is neither moved nor deleted. Once you have run Sagaro Verdict, you can delete it. MCP clients configured with the old `dump-debugger` key keep working: they connect by URL and token, which are unchanged. The MSIX package has a new identity (`Sagaro.Verdict`), so uninstall the old Dump Debugger package.

## Run locally

Requires Windows, the .NET 10 SDK version in [global.json](global.json) or a later .NET 10 one, Node 20+, and the WebView2 runtime (part of Windows 11).

`./run.ps1` does all of the steps below, skipping the web build when nothing changed, and starts the app: `./run.ps1 fixtures/deadlock.dmp` opens a dump, `./run.ps1 -Dev` runs the UI with hot reload, `./run.ps1 -NoBuild` starts the last build. The manual steps:

```bash
# 1. The web app (served to the host's WebView2).
cd web && npm install && npm run build && cd ..

# 2. The host. Builds both workers (ClrMD must match the dump's bitness, so there is an x64 and
#    an x86 one) and picks up web/dist and DumpGen for "Generate a sample".
dotnet build src/DumpDebugger.DumpGen
dotnet build src/DumpDebugger.Host -p:Platform=x64
```

The host build and publish fail if a bundled worker differs from the worker build it was copied from, or if the x86 worker isn't large-address-aware (the worker build sets that flag so x86 dumps get 4 GB of address space, not 2 GB). Pass `-p:BuildBundledWorkers=false` to bundle workers you built yourself.

Then run `src/DumpDebugger.Host/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/DumpDebugger.Host.exe`, optionally with a dump path as the first argument.

For hot reload while working on the UI, run `npm run dev` in `web/` and start the host with `DUMPDEBUGGER_WEB_URL=http://localhost:5173`.

### Test dumps

`DumpDebugger.DumpGen` captures real dumps of real problems (the request-shaped ones are an ASP.NET Core app under HTTP load):

```bash
dotnet run --project src/DumpDebugger.DumpGen -- --list
dotnet run --project src/DumpDebugger.DumpGen -- ./fixtures/deadlock.dmp --scenario deadlock
```

Scenarios:

- **Hangs**: `deadlock`, `threadpool`, `syncoverasync`, `asynclock` (an async lock awaited by its own holder, plus tasks nothing can complete), `exceptions`
- **CPU and threads**: `hotcpu` (a backtracking regex and a loop that never exits), `threads`
- **Crashes**: `crash` (unhandled exception), `stackoverflow`, `failfast`. These end the process themselves, so the runtime writes the dump as it dies, the way a real crash dump is captured.
- **Memory**: `leak` and `leak-baseline` (compare them), `finalizer`, `loh`, `httpclient`, `connpool` and `connpool-collected` (after a GC took the leaked connections), `timers`, `strings`, `events`, `pinned`, `assemblies` (an `XmlSerializer` per call and a plugin reloaded into new load contexts)
- **Healthy**, to check for false alarms: `idle-factory`, `after-burst`
- **Other**: `bigheap` (2 GB performance fixture), `inspector` (awkward values for the object inspector), `torn-heap` (a hole in the heap, as when a dump catches a thread mid-allocation), `simple`

All but `leak-baseline` and the last two groups are also behind **Generate a sample** on Home.

## Tests

On a fresh checkout, build the sample generator and both workers before running the .NET tests. You can skip these builds if you already built them with [run.ps1](run.ps1).

```bash
dotnet build src/DumpDebugger.DumpGen
dotnet build src/DumpDebugger.Worker -r win-x64
dotnet build src/DumpDebugger.Worker -r win-x86
dotnet test src/DumpDebugger.Tests          # missing fixtures are generated with DumpGen on first run
DUMPDEBUGGER_PERF=1 dotnet test src/DumpDebugger.Tests -c Release   # + the 2 GB root-path timing
DUMPDEBUGGER_X86_DUMP=path/to/x86.dmp dotnet test src/DumpDebugger.Tests  # + an x86 dump end to end (DumpGen -r win-x86 makes one)
cd web && npm ci && npm test && npm run lint && npm run typecheck
```

Every analyzer has a golden snapshot of what it says about its scenario (`src/DumpDebugger.Tests/Golden/`; `UPDATE_GOLDEN=1` to accept a deliberate change). After changing a contract in `DumpDebugger.Core`, run `npm run gen:types` in `web/`; a test fails if the generated TypeScript is stale.

`web/scripts/shot.mjs` drives the real app over WebView2's DevTools port to take screenshots and run axe-core accessibility checks (`--cdp <port>` on the host). Set `SAGARO_VERDICT_DATA_ROOT` to a scratch folder for such runs so they don't touch your own settings or recents (the tests set it for themselves).

### UI and the Gauge design system

The UI uses Gauge `6189364` (`KhaiStimpson/gauge-design-kit`), vendored unmodified in `web/src/styles/gauge/` and pinned in `GAUGE_COMMIT`. Never edit those files; app styles use `var(--gauge-*)` only. To update, run `npm run update-gauge -- <path-to-gauge-design-kit> <commit>`, which re-vendors the files and regenerates `gauge-palettes.gen.ts` and `GaugeColors.g.cs` (`npm run gen:gauge` does only the generation).

`npm run gauge-check` (in `web/`, or `./run.ps1 -Check`) checks that the vendored files and generated output match the pinned commit, runs the kit's contrast check, and fails on literal colours, unknown tokens or the old product name in user-visible strings. `npm run gauge-check -- --axe <dump.dmp>` (or `./run.ps1 -Check <dump.dmp>`) also runs axe over every view, the palette and Help in both themes, with forced colours, and at 1100px with the inspector sheet open, against the built app. CI (`.github/workflows/ci.yml`) runs the Gauge check, typecheck, lint and tests on every pull request, but not the axe pass, so run that yourself before you push UI changes.

For live troubleshooting, press **Ctrl+Shift+D** or run **Toggle live diagnostics** from the palette. The panel shows pending RPC calls with elapsed time, worker identity/build information, runtime/DAC lookup and consent events, analysis stages, and errors. It keeps the most recent 300 events in memory, including activity before the panel was opened. **Save log** downloads a local JSON report; it can contain file paths and error messages, but does not retain RPC arguments, heap pages, or dump contents. Close the panel with the same shortcut or Escape.

## Package

```powershell
./build/portable.ps1           # the portable ZIP in artifacts/portable (self-contained win-x64, as released)
```

### Release

Releases are built by `.github/workflows/release.yml`. Set `<Version>` in `Directory.Build.props` (and the matching versions in `Package.appxmanifest`, `app.manifest` and `web/package.json`; a test checks the two manifests), add the version to [CHANGELOG.md](CHANGELOG.md), merge to `main`, then push a tag on that commit: `git tag v0.1.0 && git push origin v0.1.0`. The workflow runs `build/portable.ps1` and attaches `SagaroVerdict-<version>-win-x64-portable.zip` to a GitHub release named after the tag. A tag with a suffix (`v0.2.0-beta.1`) makes a prerelease. To check the ZIP without releasing, run the workflow by hand (`gh workflow run release.yml --ref <branch>`); it uploads the ZIP as a workflow artifact instead.

### MSIX

```powershell
./build/package.ps1            # signed MSIX in artifacts/msix (self-contained: no .NET install needed)
./build/package.ps1 -Install   # also installs it (elevated: trusts the dev certificate; otherwise Developer Mode)
```

The script creates a self-signed development certificate (`CN=Sagaro Dev`) on first run. To ship to other machines, pass a real code-signing certificate with `-CertificatePath` and match its subject in `src/DumpDebugger.Host/Package.appxmanifest`.

## Project layout

| Project | Purpose |
|---|---|
| `src/DumpDebugger.Core` | Contracts (findings, entities, threads, locks, memory, compare), the RPC catalog and framing. No ClrMD |
| `src/DumpDebugger.Analysis` | ClrMD: dump loading and DAC resolution, thread/lock/heap models, the reference index and object explorer, every analyzer, the verdict |
| `src/DumpDebugger.Worker` | JSON-RPC host around Analysis, built for x86 and x64 |
| `src/DumpDebugger.Session` | Host-side services with no UI: an open dump (`DumpSession`: worker, workspace, analysis), the bridge dispatcher, recents, pins, compare |
| `src/DumpDebugger.Mcp` | The MCP server the host runs on request: the agent tools, the registry of dumps they can see, and the loopback HTTP endpoint with its token |
| `src/DumpDebugger.Host` | WinUI 3 window hosting WebView2; serves `web/dist` and bridges it to Session; MSIX manifest |
| `web/` | The UI: React + TypeScript (Vite), TanStack Query/Virtual, React Flow + ELK |
| `tools/DumpDebugger.TsGen` | Generates `web/src/contracts.gen.ts` from Core |
| `src/DumpDebugger.DumpGen` | Fixture generator: real dumps of real problems |
| `src/DumpDebugger.Tests` | Golden analyzer snapshots, bridge, compare, pins/report, MCP tools and endpoint, perf |

See [docs/redesign/](docs/redesign/) for the design (`design.html`) and the roadmap with implementation notes, and [docs/PLAN.md](docs/PLAN.md) for the original architecture rationale.

## Licence

Sagaro Verdict is released under the [MIT License](LICENSE). The download bundles third-party components under their own licences, including the .NET runtime, ClrMD and React (MIT), the Model Context Protocol SDK (Apache-2.0), elkjs (EPL-2.0) and the Windows App SDK (Microsoft Software License Terms). [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists them with their notices, and both files ship in the ZIP.
