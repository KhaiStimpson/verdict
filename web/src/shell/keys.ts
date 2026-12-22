import { viewChords, type View } from '../router';

/** The second key of a G-chord, mapped to its view (from the one chord table). */
export const chords: Record<string, View> = Object.fromEntries(
  Object.entries(viewChords).map(([view, key]) => [key.toLowerCase(), view as View]),
);

/** How long the second key of a G-chord may take (Std §10). */
export const CHORD_WINDOW_MS = 1200;

interface TargetLike {
  tagName?: string;
  isContentEditable?: boolean;
  closest?: (selector: string) => unknown;
}

/** A text field, select, editable region or combobox has focus: letters are typing, not shortcuts. */
export function isTyping(target: EventTarget | TargetLike | null): boolean {
  const el = target as TargetLike | null;
  if (!el || typeof el !== 'object') return false;
  const tag = el.tagName?.toUpperCase();
  return (
    tag === 'INPUT' ||
    tag === 'TEXTAREA' ||
    tag === 'SELECT' ||
    el.isContentEditable === true ||
    (typeof el.closest === 'function' && !!el.closest('[role="combobox"], [contenteditable="true"]'))
  );
}

/** A control has focus that Enter already activates, so a view's own Enter shortcut must leave it alone. */
export function activatesOnEnter(target: EventTarget | TargetLike | null): boolean {
  const el = target as TargetLike | null;
  return typeof el?.closest === 'function' && !!el.closest('button, a[href], summary, [role="button"], [role="link"]');
}

export interface KeyLike {
  key: string;
  ctrlKey: boolean;
  metaKey: boolean;
  altKey: boolean;
  shiftKey: boolean;
  target: EventTarget | TargetLike | null;
}

export type KeyIntent =
  | { type: 'diagnostics' }
  | { type: 'settings' }
  | { type: 'palette' }
  | { type: 'open' }
  | { type: 'report' }
  | { type: 'escape' }
  | { type: 'region'; back: boolean }
  | { type: 'help' }
  | { type: 'chord' }
  | { type: 'go'; view: View }
  | { type: 'pin' };

/**
 * What a key press means app-wide (Std §10), as data so it can be tested without a DOM.
 * pendingG is when the last G was pressed (0 for none).
 */
export function keyIntent(e: KeyLike, pendingG: number, now: number, hasDump: boolean): KeyIntent | null {
  const mod = e.ctrlKey || e.metaKey;
  const key = e.key.toLowerCase();
  if (mod && e.shiftKey && key === 'd') return { type: 'diagnostics' };
  if (mod && e.key === ',') return { type: 'settings' };
  if (mod && key === 'k') return { type: 'palette' };
  if (mod && key === 'o') return { type: 'open' };
  if (mod && key === 'e' && hasDump) return { type: 'report' };
  if (e.key === 'Escape') return { type: 'escape' };
  if (e.key === 'F6' && !mod && !e.altKey) return { type: 'region', back: e.shiftKey };
  if (isTyping(e.target) || mod || e.altKey) return null;
  if (e.key === '?') return { type: 'help' };
  if (key === 'g') return { type: 'chord' };
  if (now - pendingG < CHORD_WINDOW_MS && chords[key]) return { type: 'go', view: chords[key] };
  if (key === 'p' && hasDump) return { type: 'pin' };
  return null;
}

const visible = (el: Element | null): el is HTMLElement =>
  el instanceof HTMLElement && !el.hidden && el.getClientRects().length > 0;

const focusable =
  'button:not([disabled]), [href], input:not([disabled]), select, textarea, [tabindex]:not([tabindex="-1"])';

/** The element F6 lands on in each region: the current rail item, the view's list, the inspector. */
function regionTargets(): HTMLElement[] {
  const rail = document.querySelector('[data-region="rail"]');
  const view = document.querySelector('.main > .view');
  const column = document.querySelector('[data-region="inspector"]');
  const targets: (HTMLElement | null)[] = [
    visible(rail) ? (rail.querySelector<HTMLElement>('[aria-current="page"]') ?? rail) : null,
    visible(view)
      ? (view.querySelector<HTMLElement>('[role="listbox"]') ?? view.querySelector<HTMLElement>(focusable) ?? view)
      : null,
    visible(column) ? (column.querySelector<HTMLElement>(`.insp:not([hidden]) ${focusable}`) ?? column) : null,
  ];
  return targets.filter((t): t is HTMLElement => !!t);
}

/** F6 / Shift+F6: move focus to the next or previous region (rail, list, inspector). */
export function cycleRegion(back: boolean) {
  const targets = regionTargets();
  if (!targets.length) return;
  const regionOf = (el: Element | null) =>
    targets.findIndex((t) => {
      const region = t.closest('[data-region], .main > .view');
      return !!el && !!region && region.contains(el);
    });
  const at = regionOf(document.activeElement);
  const next = targets[(at + (back ? -1 : 1) + targets.length) % targets.length];
  if (next.tabIndex < 0 && !next.hasAttribute('tabindex')) next.tabIndex = -1;
  next.focus();
}
