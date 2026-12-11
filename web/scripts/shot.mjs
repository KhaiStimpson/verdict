// Drives the real DumpDebugger.Host over the Chrome DevTools Protocol and takes screenshots.
//
//   node scripts/shot.mjs <plan.json>
//
// plan.json: { "dump": "../fixtures/x.dmp", "size": [1480, 920], "steps": [
//   { "wait": "selector" } | { "hash": "#/threads" } | { "click": "selector" } |
//   { "eval": "js expression" } | { "key": "Control+k" } | { "sleep": 500 } | { "shot": "name" } |
//   { "viewport": [1100, 920] } (emulate a window size; null restores the real one) ] }
//
// Screenshots land in web/shots/<name>.png. The host is launched with --cdp and killed at the end.
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const here = dirname(fileURLToPath(import.meta.url));
const webRoot = resolve(here, '..');
const repo = resolve(webRoot, '..');
const plan = JSON.parse(readFileSync(resolve(process.argv[2] ?? 'shots.json'), 'utf8'));
const port = plan.port ?? 9333;

function findHostExe() {
  const base = join(repo, 'src', 'DumpDebugger.Host', 'bin');
  const found = [];
  const walk = (d) => {
    for (const n of readdirSync(d)) {
      const p = join(d, n);
      if (statSync(p).isDirectory()) walk(p);
      else if (n === 'DumpDebugger.Host.exe') found.push(p);
    }
  };
  if (existsSync(base)) walk(base);
  found.sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
  if (!found.length) throw new Error('DumpDebugger.Host.exe not found; build the host first.');
  return found[0];
}

const exe = plan.attach ? '(attached)' : plan.exe ? resolve(plan.exe) : findHostExe();
const args = ['--cdp', String(port)];
if (plan.dump) args.unshift(resolve(webRoot, plan.dump));
console.log(`launching ${exe} ${args.join(' ')}`);
// plan.attach: the app was started elsewhere (e.g. inside its MSIX package) with --cdp.
const host = plan.attach
  ? { kill() {} }
  : spawn(exe, args, { stdio: 'ignore', env: { ...process.env, ...(plan.env ?? {}) } });

const deadline = Date.now() + 30_000;
let browser;
while (!browser) {
  try {
    browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  } catch (e) {
    if (Date.now() > deadline) throw e;
    await new Promise((r) => setTimeout(r, 300));
  }
}

let page;
while (!page) {
  page = browser
    .contexts()
    .flatMap((c) => c.pages())
    .find((p) => !p.url().startsWith('devtools'));
  if (!page) await new Promise((r) => setTimeout(r, 200));
}

// Page errors always, and console messages with plan.console, so a broken page says why.
page.on('pageerror', (e) => console.log(`page error: ${e.message}`));
if (plan.console) {
  page.on('console', (m) => console.log(`console.${m.type()}: ${m.text()}`));
  page.on('requestfailed', (r) => console.log(`request failed: ${r.url()}`));
}

mkdirSync(join(webRoot, 'shots'), { recursive: true });
try {
  for (const step of plan.steps) {
    if (step.wait) await page.waitForSelector(step.wait, { timeout: step.timeout ?? 30_000 });
    if (step.hash) await page.evaluate((h) => (location.hash = h), step.hash);
    if (step.click) await page.click(step.click, { timeout: step.timeout ?? 10_000 });
    if (step.eval) console.log('eval →', await page.evaluate(step.eval));
    if (step.evalToFile) {
      writeFileSync(resolve(webRoot, step.file), String(await page.evaluate(step.evalToFile)));
      console.log(`wrote → ${step.file}`);
    }
    if (step.fill) await page.fill(step.fill, step.value ?? '');
    if (step.axe) {
      const axeSource = readFileSync(join(webRoot, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');
      const result = await page.evaluate(
        `${axeSource}; axe.run(document, { resultTypes: ['violations'] }).then(r => r.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.length, help: v.help, targets: v.nodes.slice(0, 3).map(n => n.target.join(' ')) })))`,
      );
      writeFileSync(join(webRoot, 'shots', `axe-${step.axe}.json`), JSON.stringify(result, null, 2));
      console.log(`axe ${step.axe}: ${result.length} violation type(s)`);
      for (const v of result) console.log(`   [${v.impact}] ${v.id} ×${v.nodes}: ${v.help} — ${v.targets.join(' | ')}`);
    }
    if (step.viewport !== undefined) {
      if (step.viewport) await page.setViewportSize({ width: step.viewport[0], height: step.viewport[1] });
      else {
        const cdp = await page.context().newCDPSession(page);
        await cdp.send('Emulation.clearDeviceMetricsOverride');
        await cdp.detach();
      }
    }
    if (step.key) await page.keyboard.press(step.key);
    if (step.type) await page.keyboard.type(step.type);
    if (step.sleep) await new Promise((r) => setTimeout(r, step.sleep));
    if (step.shot) {
      await new Promise((r) => setTimeout(r, 250));
      const out = join(webRoot, 'shots', `${step.shot}.png`);
      await page.screenshot({ path: out });
      console.log(`shot → ${out}`);
    }
  }
} finally {
  await browser.close().catch(() => {});
  host.kill();
}
