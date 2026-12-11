// Gauge check step 5: axe over every web surface of the real app (Sagaro app standard §12).
//
//   node scripts/gauge-axe.mjs <dump.dmp> [--port 9350]
//
// Launches the built DumpDebugger.Host over CDP (like shot.mjs) once per theme, with a throwaway
// data root so the user's settings and recents are untouched, and runs axe at 1280px on Home,
// Diagnosis, Threads, Locks, Memory, Objects, Compare, Report, Settings and About, the palette
// and Help; again with forced-colors: active emulated; and at 1100px with the inspector sheet
// open. There is no 320px pass: Verdict is a desktop app (Std §3). Exits non-zero on any
// violation.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { chromium } from 'playwright-core';
import { repoRoot, webRoot } from './gauge-lib.mjs';

const args = process.argv.slice(2);
const dump = args.find((a) => !a.startsWith('--'));
const portArg = args.indexOf('--port');
const basePort = portArg >= 0 ? Number(args[portArg + 1]) : 9350;
if (!dump || !existsSync(dump)) {
  console.error('Usage: node scripts/gauge-axe.mjs <dump.dmp> [--port 9350]');
  process.exit(2);
}

function findHostExe() {
  const found = [];
  const walk = (d) => {
    for (const n of readdirSync(d)) {
      const p = join(d, n);
      if (statSync(p).isDirectory()) walk(p);
      else if (n === 'DumpDebugger.Host.exe') found.push(p);
    }
  };
  const base = join(repoRoot, 'src', 'DumpDebugger.Host', 'bin');
  if (existsSync(base)) walk(base);
  found.sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
  if (!found.length) throw new Error('DumpDebugger.Host.exe not found; build the host first.');
  return found[0];
}

const axeSource = readFileSync(join(webRoot, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');
const views = ['home', 'diagnosis', 'threads', 'locks', 'memory', 'objects', 'compare', 'report', 'settings', 'about'];
const problems = [];

// Under emulated forced colours axe's color-contrast reads some authored colours instead of the
// forced system ones (the computed style is CanvasText on Canvas), so that one rule is skipped
// there. Forced-colour regressions show up as structure problems or in the Night sky check.
async function axe(page, name, forced = false) {
  await page.evaluate(axeSource);
  const options = forced
    ? { resultTypes: ['violations'], rules: { 'color-contrast': { enabled: false } } }
    : { resultTypes: ['violations'] };
  const result = await page.evaluate(
    (o) =>
      axe.run(document, o).then((r) =>
        r.violations.map((v) => ({
          id: v.id,
          impact: v.impact,
          help: v.help,
          targets: v.nodes.slice(0, 3).map((n) => {
            const d = n.any?.[0]?.data;
            return n.target.join(' ') + (d && d.fgColor ? ` (${d.fgColor} on ${d.bgColor}, ${d.contrastRatio}:1)` : '');
          }),
        })),
      ),
    options,
  );
  console.log(`${result.length ? 'FAIL' : 'pass'}  ${name}${result.length ? ` (${result.length})` : ''}`);
  for (const v of result) problems.push(`${name}: [${v.impact}] ${v.id} ${v.help} — ${v.targets.join(' | ')}`);
}

const settle = (ms = 700) => new Promise((r) => setTimeout(r, ms));

async function runTheme(theme, port) {
  const root = mkdtempSync(join(tmpdir(), `verdict-axe-${theme}-`));
  writeFileSync(
    join(root, 'settings.json'),
    JSON.stringify({ Theme: theme, ReducedMotion: 'On', InspectorWidth: 360, ThemeMigrated: true }),
  );
  const host = spawn(findHostExe(), [resolve(dump), '--cdp', String(port)], {
    stdio: 'ignore',
    env: { ...process.env, SAGARO_VERDICT_DATA_ROOT: root },
  });
  let browser;
  try {
    const deadline = Date.now() + 30_000;
    while (!browser) {
      try {
        browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
      } catch (e) {
        if (Date.now() > deadline) throw e;
        await settle(300);
      }
    }
    let page;
    while (!page) {
      page = browser
        .contexts()
        .flatMap((c) => c.pages())
        .find((p) => !p.url().startsWith('devtools'));
      if (!page) await settle(200);
    }
    await page.setViewportSize({ width: 1280, height: 860 });
    await page.waitForSelector('.verdict', { timeout: 120_000 });
    const t = theme.toLowerCase();

    for (const forced of [false, true]) {
      await page.emulateMedia({ forcedColors: forced ? 'active' : 'none' });
      const tag = `${t}${forced ? ' forced-colors' : ''}`;
      for (const v of views) {
        await page.evaluate((h) => (location.hash = h), `#/${v}`);
        await settle(v === 'locks' || v === 'memory' ? 1500 : 700);
        await axe(page, `${tag} ${v}`, forced);
      }
      await page.evaluate(() => (location.hash = '#/diagnosis'));
      await settle();
      await page.keyboard.press('Control+k');
      await settle();
      await axe(page, `${tag} palette`, forced);
      await page.keyboard.press('Escape');
      await page.keyboard.press('?');
      await settle();
      await axe(page, `${tag} help`, forced);
      await page.keyboard.press('Escape');
    }

    await page.emulateMedia({ forcedColors: 'none' });
    await page.setViewportSize({ width: 1100, height: 860 });
    await page.evaluate(() => (location.hash = '#/threads'));
    await page.waitForSelector('.trow');
    await page.click('.trow >> nth=2');
    await settle();
    await axe(page, `${t} 1100px inspector sheet`);
  } finally {
    await browser?.close().catch(() => {});
    host.kill();
    await settle(500);
    rmSync(root, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
  }
}

await runTheme('Dark', basePort);
await runTheme('Light', basePort + 1);
if (problems.length) {
  console.error(`\n${problems.length} axe violation(s):\n${problems.map((p) => `  ${p}`).join('\n')}`);
  process.exit(1);
}
console.log('\naxe: no violations.');
