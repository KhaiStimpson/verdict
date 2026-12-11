// Design tokens for code that renders colour outside a stylesheet.
// `colors` are CSS variable references, so SVG, inline styles and React Flow edges follow the
// active theme. `palettes` and `fonts` are literal values for output that leaves the page (the
// exported report); they are generated from the vendored Gauge tokens.json (npm run gen:gauge).
import { palettes, type GaugeColor } from './gauge-palettes.gen';

export { fonts, palettes } from './gauge-palettes.gen';
export type { GaugeColor } from './gauge-palettes.gen';

export type ThemeName = keyof typeof palettes;

const cssVar = (key: string) =>
  `var(--gauge-${key
    .replace(/([A-Z])/g, '-$1')
    .replace(/(\d)/, '-$1')
    .toLowerCase()})`;

/** `var(--gauge-…)` references for every colour token: `colors.critDim` is `var(--gauge-crit-dim)`. */
export const colors = Object.fromEntries(Object.keys(palettes.dark).map((k) => [k, cssVar(k)])) as Record<
  GaugeColor,
  string
>;
