// The Gauge check (Sagaro app standard §12). Exits non-zero when any step fails.
//
//   npm run gauge-check                          every static step
//   npm run gauge-check -- --axe <dump.dmp>      and step 5, axe over the built app (scripts/gauge-axe.mjs)
//
// Steps:
//   1. drift      vendored kit files match GAUGE_COMMIT; generated files match a fresh generation
//   2. contrast   the kit's check-contrast.py against the vendored tokens.json
//   3. colours    no literal colours in app styles, markup or native code
//   4. tokens     every var(--gauge-…) exists in theme.css; no other custom properties are read
//   5. axe        (with --axe) every view, the palette and Help, both themes, forced colours, 1100px
//   6. names      no pre-Sagaro product name ("Dump Debugger") where a user can see it
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, readdirSync, rmSync, statSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join, relative } from 'node:path';
import {
  GAUGE_FILES,
  gaugeDir,
  generatedFiles,
  readGaugeCommit,
  readVendored,
  repoRoot,
  sha256,
  webRoot,
} from './gauge-lib.mjs';

const failures = [];
const fail = (step, message) => failures.push(`[${step}] ${message}`);
const rel = (p) => relative(repoRoot, p).replace(/\\/g, '/');
const lf = (s) => s.replace(/\r\n/g, '\n');

/** Files under dir (recursive) whose name passes filter. */
function walk(dir, filter, out = []) {
  for (const name of readdirSync(dir)) {
    if (name === 'node_modules' || name === 'bin' || name === 'obj' || name === 'dist') continue;
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p, filter, out);
    else if (filter(p)) out.push(p);
  }
  return out;
}

/** App-owned web sources: everything in src/ except the vendored kit and generated code. */
const webSources = (exts) =>
  walk(join(webRoot, 'src'), (p) => exts.some((e) => p.endsWith(e))).filter(
    (p) => !p.startsWith(gaugeDir) && !p.endsWith('.gen.ts'),
  );

// ---- 1. drift -------------------------------------------------------------------------------
function drift() {
  const { commit, hashes } = readGaugeCommit();
  for (const file of GAUGE_FILES) {
    const actual = sha256(readVendored(file));
    if (!hashes[file]) fail('drift', `${file} has no hash in GAUGE_COMMIT`);
    else if (hashes[file] !== actual) fail('drift', `${file} differs from Gauge ${commit.slice(0, 7)}; re-vendor it`);
  }
  for (const css of GAUGE_FILES.filter((f) => f.endsWith('.css'))) {
    const first = readFileSync(join(gaugeDir, css), 'utf8').split(/\r?\n/)[0];
    if (!first.includes(`Gauge ${commit.slice(0, 7)}`))
      fail('drift', `${css} header doesn't name ${commit.slice(0, 7)}`);
  }
  const tmp = mkdtempSync(join(tmpdir(), 'gauge-gen-'));
  try {
    execFileSync(process.execPath, [join(webRoot, 'scripts', 'gen-gauge.mjs'), '--out', tmp], { stdio: 'pipe' });
    for (const target of Object.values(generatedFiles)) {
      const fresh = lf(readFileSync(join(tmp, basename(target)), 'utf8'));
      let current = '';
      try {
        current = lf(readFileSync(target, 'utf8'));
      } catch {
        // missing counts as stale
      }
      if (fresh !== current) fail('drift', `${rel(target)} is stale; run npm run gen:gauge`);
    }
  } finally {
    rmSync(tmp, { recursive: true, force: true });
  }
}

// ---- 2. contrast ----------------------------------------------------------------------------
function contrast() {
  for (const python of ['python', 'py', 'python3']) {
    try {
      execFileSync(python, [join(gaugeDir, 'check-contrast.py')], { stdio: 'pipe' });
      return;
    } catch (e) {
      if (e.code === 'ENOENT') continue;
      fail('contrast', lf(String(e.stdout ?? '') + String(e.stderr ?? '')).trim() || 'check-contrast.py failed');
      return;
    }
  }
  fail('contrast', 'Python is not on PATH; it is needed for check-contrast.py');
}

// ---- 3. literal colours --------------------------------------------------------------------
// Colours come from tokens. Allowed: transparent, currentColor, the platform close-button red
// and the forced-colour system keywords.
const NAMED =
  'white|black|red|green|blue|gray|grey|silver|maroon|purple|fuchsia|lime|olive|yellow|navy|teal|aqua|orange|pink|brown|gold|cyan|magenta|ivory|beige|tan|coral|salmon|crimson|indigo|violet';
const COLOUR_PROPS =
  '(?:color|background(?:-color)?|border(?:-[a-z]+)*|outline(?:-color)?|fill|stroke|box-shadow|text-decoration(?:-color)?|caret-color|accent-color)';
const LITERAL = [
  /#[0-9a-fA-F]{3,8}\b/g,
  /\b(?:rgba?|hsla?)\(/g,
  /\bcolor-mix\(/g,
  new RegExp(`${COLOUR_PROPS}\\s*:[^;{}]*\\b(?:${NAMED})\\b`, 'gi'),
];
const COLOUR_ALLOWED = [/#C42B1C\b/gi];
function colours() {
  const files = [
    ...webSources(['.css', '.ts', '.tsx']).filter((p) => !/\.test\.tsx?$/.test(p)),
    ...walk(join(repoRoot, 'src'), (p) => /\.(xaml|cs)$/.test(p)).filter(
      (p) => !p.includes('DumpDebugger.Tests') && !p.endsWith('.g.cs'),
    ),
  ];
  for (const file of files) {
    const css = file.endsWith('.css');
    readFileSync(file, 'utf8')
      .split(/\r?\n/)
      .forEach((line, i) => {
        // In code, only string literals and comments can hold a colour; "#14" style ids are
        // too short to match, and entity URIs never hold a 3+ digit hex run after '#'.
        const text = COLOUR_ALLOWED.reduce((s, re) => s.replace(re, ''), line);
        if (!css && /^\s*(\/\/|\*|\/\*)/.test(text)) return;
        for (const re of LITERAL) {
          re.lastIndex = 0;
          if (re.test(text)) {
            fail('colours', `${rel(file)}:${i + 1} ${line.trim().slice(0, 100)}`);
            break;
          }
        }
      });
  }
}

// ---- 4. unknown tokens ----------------------------------------------------------------------
function tokens() {
  const theme = readFileSync(join(gaugeDir, 'theme.css'), 'utf8');
  const defined = new Set([...theme.matchAll(/(--gauge-[a-z0-9-]+)\s*:/g)].map((m) => m[1]));
  // Kit component properties that app code may set.
  const componentProps = new Set(['--g-value', '--g-panel-from']);
  for (const file of webSources(['.css', '.ts', '.tsx'])) {
    const lines = readFileSync(file, 'utf8').split(/\r?\n/);
    lines.forEach((line, i) => {
      for (const m of line.matchAll(/var\(\s*(--[a-zA-Z0-9-]+)(?![a-zA-Z0-9-]|\$\{|…)/g)) {
        const name = m[1];
        const ok = name.startsWith('--gauge-') ? defined.has(name) : componentProps.has(name);
        if (!ok) fail('tokens', `${rel(file)}:${i + 1} ${name} is not a Gauge token`);
      }
      // Template-built names (var(--gauge-tm-${n})) are checked by their prefix.
      for (const m of line.matchAll(/var\(--gauge-([a-z0-9-]*)\$\{/g)) {
        if (![...defined].some((d) => d.startsWith(`--gauge-${m[1]}`)))
          fail('tokens', `${rel(file)}:${i + 1} --gauge-${m[1]}… matches no Gauge token`);
      }
    });
  }
}

// ---- 6. old names --------------------------------------------------------------------------
// User-visible strings live in the web app, the XAML and manifest, and the host, session and MCP
// code (server name, tool descriptions, errors). Internal identifiers (C# namespaces, the
// virtual host name, deprecated aliases kept on purpose) are allowed.
const OLD_NAME = /Dump Debugger|dump-?debugger/i;
const NAME_ALLOWED = [
  /\bDumpDebugger\b/g, // C# namespaces, projects and assemblies (not user-visible)
  /\bDUMPDEBUGGER_[A-Z0-9_]+/g, // environment variables users may have set
  /app\.dumpdebugger\.local/g, // the WebView's virtual host name
  /dump-debugger-web/g, // the npm package name
  /dump-debugger-fixture-object/g, // data inside a generated fixture dump
  /github\.com\/KhaiStimpson\/dump-debugger/g, // the repository's URL (the repo keeps its name)
];
function names() {
  const roots = [
    ...walk(join(repoRoot, 'src'), (p) => /\.(cs|xaml|appxmanifest)$/.test(p)).filter(
      (p) => !p.includes(`${'DumpDebugger.Tests'}`) && !p.endsWith('.g.cs'),
    ),
    // Tests aren't user-visible: they name the old identifiers on purpose (aliases, migration).
    ...webSources(['.ts', '.tsx', '.css']).filter((p) => !/\.test\.tsx?$/.test(p)),
    join(webRoot, 'index.html'),
  ];
  for (const file of roots) {
    readFileSync(file, 'utf8')
      .split(/\r?\n/)
      .forEach((line, i) => {
        // A line that names an old identifier on purpose says so.
        if (/[Dd]eprecated|pre-Sagaro/.test(line)) return;
        const rest = NAME_ALLOWED.reduce((s, re) => s.replace(re, ''), line);
        if (OLD_NAME.test(rest)) fail('names', `${rel(file)}:${i + 1} ${line.trim().slice(0, 100)}`);
      });
  }
}

const steps = { drift, contrast, colours, tokens, names };
for (const [name, run] of Object.entries(steps)) {
  const before = failures.length;
  run();
  console.log(`${failures.length === before ? 'pass' : 'FAIL'}  ${name}`);
}
if (failures.length) {
  console.error(`\n${failures.length} problem(s):\n${failures.map((f) => `  ${f}`).join('\n')}`);
  process.exit(1);
}

const axeAt = process.argv.indexOf('--axe');
if (axeAt > 0) {
  console.log('\naxe (step 5):');
  try {
    execFileSync(process.execPath, [join(webRoot, 'scripts', 'gauge-axe.mjs'), process.argv[axeAt + 1] ?? ''], {
      stdio: 'inherit',
    });
  } catch {
    process.exit(1);
  }
}
console.log('\nGauge check passed.');
