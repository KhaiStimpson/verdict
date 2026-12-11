// Vendors the Gauge design kit at a commit into src/styles/gauge/ and regenerates what's built
// from it.
//
//   node scripts/update-gauge.mjs <path-to-gauge-design-kit> <commit>
//
// The files are read from the commit with `git show`, not from the kit's working tree, so local
// edits there can't leak in. Each CSS file gets a one-line header naming the commit; the
// SHA-256 of every file as it is in the kit goes into GAUGE_COMMIT, which gauge-check compares.
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { GAUGE_FILES, gaugeHeader, sha256 } from './gauge-lib.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const webRoot = resolve(here, '..');
const out = join(webRoot, 'src', 'styles', 'gauge');

const [kit, commitArg] = process.argv.slice(2);
if (!kit || !commitArg) {
  console.error('Usage: node scripts/update-gauge.mjs <path-to-gauge-design-kit> <commit>');
  process.exit(1);
}

const git = (...args) => execFileSync('git', ['-C', resolve(kit), ...args], { maxBuffer: 64 * 1024 * 1024 });
const commit = git('rev-parse', `${commitArg}^{commit}`).toString().trim();
const short = commit.slice(0, 7);

mkdirSync(out, { recursive: true });
const lines = [commit];
for (const file of GAUGE_FILES) {
  // Normalise to LF so the hash doesn't depend on how git checked the kit out.
  const original = git('show', `${commit}:${file}`).toString('utf8').replace(/\r\n/g, '\n');
  lines.push(`${sha256(original)}  ${file}`);
  const vendored = file.endsWith('.css') ? `${gaugeHeader(short)}\n${original}` : original;
  writeFileSync(join(out, file), vendored);
  console.log(`vendored ${file}`);
}
writeFileSync(join(out, 'GAUGE_COMMIT'), `${lines.join('\n')}\n`);
console.log(`GAUGE_COMMIT → ${short}`);

execFileSync(process.execPath, [join(here, 'gen-gauge.mjs')], { stdio: 'inherit' });
