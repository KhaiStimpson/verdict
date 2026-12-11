// Gauge motion tokens read at run time, for code that animates outside CSS (React Flow's
// fitView, loading timers). The kit drops the durations to 0ms under reduced motion, so a
// value read here already honours the user's setting.

/** A Gauge time token in milliseconds, e.g. tokenMs('motion-slow') is 240 (0 under reduced motion). */
export function tokenMs(name: string, fallback = 0): number {
  if (typeof document === 'undefined' || typeof getComputedStyle !== 'function') return fallback;
  const raw = getComputedStyle(document.documentElement).getPropertyValue(`--gauge-${name}`).trim();
  const m = /^(-?[\d.]+)(ms|s)$/.exec(raw);
  if (!m) return fallback;
  return m[2] === 's' ? parseFloat(m[1]) * 1000 : parseFloat(m[1]);
}
