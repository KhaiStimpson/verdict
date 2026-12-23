# Notes for agents

Sagaro Verdict opens a .NET memory dump and explains why the app hung, crashed or used too much memory. The code name, and every C# namespace, is `DumpDebugger.*`. User-visible text says "Sagaro Verdict", or "Verdict" in the title bar.

## Where things live

| Path | What |
|---|---|
| `src/DumpDebugger.Core` | Contracts, the RPC catalogue and framing. Shared by everything, no ClrMD |
| `src/DumpDebugger.Analysis` | Reads the dump: models, one analyzer per finding, the verdict |
| `src/DumpDebugger.Worker` | Runs Analysis in its own process, one build per bitness |
| `src/DumpDebugger.Session` | An open dump, settings, recents, pins and compare. No UI |
| `src/DumpDebugger.Mcp` | The MCP server for agents |
| `src/DumpDebugger.Host` | The WinUI window around WebView2 |
| `web/` | The UI: React and TypeScript |
| `src/DumpDebugger.DumpGen` | Captures real dumps of known problems, for tests and samples |
| `src/DumpDebugger.Tests` | All .NET tests. `Golden/` holds what each analyzer should say |

## Check before you finish

```bash
dotnet build src/DumpDebugger.Worker -r win-x64   # and again with win-x86: the tests start both
dotnet test src/DumpDebugger.Tests                # captures missing fixtures on the first run
cd web && npm run typecheck && npm run lint && npm run format:check && npm test && npm run gauge-check
```

After a UI change, also run `npm run gauge-check -- --axe <dump>` with the web app and the host built. CI doesn't run that one.

## What not to break

- **Saved files:** `<dump>.verdict/` (diagnosis, snapshot, pins), its fallback under `%LOCALAPPDATA%\Sagaro\Verdict\Workspaces`, and `%LOCALAPPDATA%\Sagaro\Verdict\settings.json`. Old ones must still load. `SavedFormatTests.cs` pins them.
- **Names other programs use:** MCP tool names, RPC method names and finding IDs.
- **Cached results:** raise `Engine.Version` when an analyzer's output changes, or users keep seeing the old answer.
- **Goldens:** a changed golden is a changed answer. Read the diff before accepting it with `UPDATE_GOLDEN=1`.
- **Entity URIs** are built in both `Entities.cs` and `web/src/entities.ts`, and must match exactly.
- **Generated files,** never edited by hand: `web/src/contracts.gen.ts` (`npm run gen:types`), and `web/src/styles/gauge-palettes.gen.ts` and `src/DumpDebugger.Host/GaugeColors.g.cs` (`npm run gen:gauge`).

## Code rules and style

`Sagaro.Rules` and its Essentials pack run in every build. A new violation is an error:

| Rule | Reports |
|---|---|
| SR5000 | reading the system clock |
| SR5010 | `Thread.Sleep` |
| SR5011 | blocking on a task |
| SR5020 | `new HttpClient()` |
| SR5030 | `Console.Write*`, in the host only |

- **Where they are set:** `WarningsAsErrors` in `Directory.Build.props` makes them errors, and wins over an `.editorconfig` severity of `none`. A project's own `.sagaro/rules/` switches a rule on or off there. All but SR5030 are off in `DumpGen`, which writes bad code on purpose.
- **To allow one line,** put `#pragma warning disable SR5010 // the reason` before it and `restore` after it.
- **There is no baseline.** The violations that were there when the rules arrived are fixed. Don't record a new one: fix the code, or allow the one line.
- **The build decides, not the CLI:** the CLI reports these rules as warnings, so `check` exits 0 on a new violation. Don't use `-warnaserror` for them: an unchanged second build would then pass.

```bash
dotnet tool restore && dotnet restore
dotnet sagaro-rules check             # findings
dotnet sagaro-rules baseline status   # should say there are none
```

`.editorconfig` holds the shared Sagaro style. Its "Enforced in the build" rules fail the build; a rule that is a suggestion or off says why. So do the "Analyzers" rules below them, and `#pragma` allows one line of those too, with a reason. Don't reformat code you aren't changing.

Every warning fails the build, Microsoft's recommended analyzers included. A new security advisory for a package is a warning too (NU1901 to NU1904), so it stops the build until the package is updated. Package versions live only in `Directory.Packages.props`.

`global.json` sets the .NET SDK for local builds, CI and releases: that version or a later .NET 10 one, never .NET 11. A new SDK can bring new analyzer rules, so change it in its own PR.

## UI rules

The UI uses the Gauge design system `6189364`, vendored in `web/src/styles/gauge/`. Never edit those files. App CSS lives in `web/src/styles/app/`, one file per view, and uses `var(--gauge-*)` tokens and the kit's `g-` classes only; no literal colours. Follow DESIGN.md, COMPONENTS.md and PLATFORMS.md in `KhaiStimpson/gauge-design-kit` (on Khai's machine, `C:\Dev\repos\gauge-design-kit`) and the Sagaro app standard.

## Running the app

Set `SAGARO_VERDICT_DATA_ROOT` to a scratch folder first, so you don't touch the user's own settings and recents. Then `./run.ps1 <dump>`.
