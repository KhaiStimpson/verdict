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

- **Saved files:** `<dump>.verdict/` (diagnosis, snapshot, pins) and `%LOCALAPPDATA%\Sagaro\Verdict\settings.json`. Old ones must still load. `SavedFormatTests.cs` pins them.
- **Names other programs use:** MCP tool names, RPC method names and finding IDs.
- **Cached results:** raise `Engine.Version` when an analyzer's output changes, or users keep seeing the old answer.
- **Goldens:** a changed golden is a changed answer. Read the diff before accepting it with `UPDATE_GOLDEN=1`.
- **Entity URIs** are built in both `Entities.cs` and `web/src/entities.ts`, and must match exactly.
- **Generated files,** never edited by hand: `web/src/contracts.gen.ts` (`npm run gen:types`), and `web/src/styles/gauge-palettes.gen.ts` and `src/DumpDebugger.Host/GaugeColors.g.cs` (`npm run gen:gauge`).

## UI rules

The UI uses the Gauge design system `6189364`, vendored in `web/src/styles/gauge/`. Never edit those files. App CSS lives in `web/src/styles/app/`, one file per view, and uses `var(--gauge-*)` tokens and the kit's `g-` classes only; no literal colours. Follow DESIGN.md, COMPONENTS.md and PLATFORMS.md in `KhaiStimpson/gauge-design-kit` (on Khai's machine, `C:\Dev\repos\gauge-design-kit`) and the Sagaro app standard.

## Running the app

Set `SAGARO_VERDICT_DATA_ROOT` to a scratch folder first, so you don't touch the user's own settings and recents. Then `./run.ps1 <dump>`.
