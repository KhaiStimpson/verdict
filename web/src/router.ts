import { useSyncExternalStore } from 'react';

export type View =
  | 'home'
  | 'analyzing'
  | 'diagnosis'
  | 'threads'
  | 'locks'
  | 'memory'
  | 'objects'
  | 'compare'
  | 'report'
  | 'settings'
  | 'about';

export const views: View[] = [
  'home',
  'analyzing',
  'diagnosis',
  'threads',
  'locks',
  'memory',
  'objects',
  'compare',
  'report',
  'settings',
  'about',
];

/** Views that work without an open dump. */
export const dumpFreeViews: View[] = ['home', 'analyzing', 'compare', 'settings', 'about'];

/** Display names, for the rail, the palette and the page heading. */
export const viewLabels: Record<View, string> = {
  home: 'Home',
  analyzing: 'Analyzing',
  diagnosis: 'Diagnosis',
  threads: 'Threads',
  locks: 'Locks',
  memory: 'Memory',
  objects: 'Objects',
  compare: 'Compare',
  report: 'Report',
  settings: 'Settings',
  about: 'About',
};

/** The second key of each view's G-chord (Std §10: the view's initial). */
export const viewChords: Partial<Record<View, string>> = {
  home: 'H',
  diagnosis: 'D',
  threads: 'T',
  locks: 'L',
  memory: 'M',
  objects: 'O',
  compare: 'C',
  report: 'R',
  settings: 'S',
  about: 'A',
};

/** The product's one-line description (sagaro-site tools.ts), for About and the MSIX manifest. */
export const productLine =
  'A plain-English verdict on a .NET memory dump, with every claim one click from the evidence.';

/** The product's full name, as the window title and About show it. */
export const productName = 'Sagaro Verdict';

export interface Route {
  view: View;
  /** Optional view argument, e.g. #/objects/0x1234 or #/memory/System.Byte[] */
  arg?: string;
}

function parse(): Route {
  const hash = typeof location === 'undefined' ? '' : location.hash;
  const [, v, ...rest] = hash.replace(/^#/, '').split('/');
  const view = (views as string[]).includes(v) ? (v as View) : 'home';
  const arg = rest.length ? decodeURIComponent(rest.join('/')) : undefined;
  return { view, arg };
}

let current = parse();
const listeners = new Set<() => void>();
if (typeof window !== 'undefined')
  window.addEventListener('hashchange', () => {
    current = parse();
    listeners.forEach((l) => l());
  });

export function navigate(view: View, arg?: string): void {
  const next = `#/${view}${arg ? `/${encodeURIComponent(arg)}` : ''}`;
  if (location.hash !== next) location.hash = next;
}

export function useRoute(): Route {
  return useSyncExternalStore(
    (cb) => {
      listeners.add(cb);
      return () => listeners.delete(cb);
    },
    () => current,
  );
}
