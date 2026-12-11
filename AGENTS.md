# Notes for agents

- **Product name:** Sagaro Verdict (code name and C# namespaces: `DumpDebugger.*`). User-visible text says "Sagaro Verdict", or "Verdict" in the title bar.
- **UI:** the web UI in `web/` uses the Gauge design system `6189364`, vendored in `web/src/styles/gauge/`. Never edit those files. App CSS uses `var(--gauge-*)` tokens and the kit's `g-` classes only; no literal colours. Follow `C:\Dev\repos\gauge-design-kit` (DESIGN.md, COMPONENTS.md, PLATFORMS.md) and the Sagaro app standard.
- **Check before you finish:** `npm run gauge-check` in `web/` (add `-- --axe <dump>` after UI changes, with the host built), plus `npm run typecheck`, `npm run lint`, `npm test` and `dotnet test src/DumpDebugger.Tests`.
- **Generated files:** `web/src/styles/gauge-palettes.gen.ts` and `src/DumpDebugger.Host/GaugeColors.g.cs` come from `npm run gen:gauge`; `web/src/contracts.gen.ts` from `npm run gen:types`. Don't edit them by hand.
- **Settings and data:** `%LOCALAPPDATA%\Sagaro\Verdict\` (`settings.json` and the rest). Set `SAGARO_VERDICT_DATA_ROOT` to a scratch folder when you run the app for screenshots.
