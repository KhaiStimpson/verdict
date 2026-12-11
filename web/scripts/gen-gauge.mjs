// Generates the code that needs Gauge colours as literal values, from the vendored tokens.json:
//   web/src/styles/gauge-palettes.gen.ts        hex palettes and font stacks for exports
//   src/DumpDebugger.Host/GaugeColors.g.cs      Windows.UI.Color values for the native chrome
//
//   node scripts/gen-gauge.mjs [--out <dir>]
//
// With --out, both files are written to <dir> instead (gauge-check uses this to diff).
import { mkdirSync, writeFileSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';
import { generatedFiles, loadTokens, renderGaugeColorsCs, renderPalettesTs } from './gauge-lib.mjs';

const outIndex = process.argv.indexOf('--out');
const outDir = outIndex > 0 ? resolve(process.argv[outIndex + 1]) : null;
const target = (path) => (outDir ? join(outDir, basename(path)) : path);
if (outDir) mkdirSync(outDir, { recursive: true });

const tokens = loadTokens();
writeFileSync(target(generatedFiles.ts), renderPalettesTs(tokens));
writeFileSync(target(generatedFiles.cs), renderGaugeColorsCs(tokens));
console.log(`generated ${target(generatedFiles.ts)}\ngenerated ${target(generatedFiles.cs)}`);
