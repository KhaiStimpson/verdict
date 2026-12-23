import { create } from 'zustand';
import type { AppSettings, ReducedMotionPreference, SettingsPatch, ThemePreference } from '../contracts.gen';
import { rpc } from '../rpc/client';
import type { ThemeName } from '../styles/tokens';

export type { ReducedMotionPreference, ThemePreference };

export const themeLabels: Record<ThemePreference, string> = { system: 'System', light: 'Light', dark: 'Dark' };
export const motionLabels: Record<ReducedMotionPreference, string> = { system: 'System', on: 'On', off: 'Off' };

export const DEFAULT_INSPECTOR_WIDTH = 360;
export const MIN_INSPECTOR_WIDTH = 300;

/** Deprecated: the pre-Sagaro theme key, read once and carried into settings.json. */
const LEGACY_THEME_KEY = 'dumpdebugger.theme'; // pre-Sagaro storage key

const systemQuery = () =>
  typeof window !== 'undefined' && window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)') : null;

/** What Windows is set to; dark when it can't be read. */
export const systemTheme = (): ThemeName => (systemQuery()?.matches ? 'light' : 'dark');

const resolve = (p: ThemePreference): ThemeName => (p === 'system' ? systemTheme() : p);

/** The theme the host injected before the page's scripts ran (data-theme), if any. */
const injected = (): ThemeName | undefined => {
  const t = typeof document !== 'undefined' ? document.documentElement.dataset.theme : undefined;
  return t === 'light' || t === 'dark' ? t : undefined;
};

/** What Settings says when a change couldn't be saved. The host words a failed MCP change the same way. */
export const SAVE_FAILED =
  "Couldn't save the change, so the previous setting is still in use. Another program may have the settings file open. Try again in a moment.";

type Appearance = Pick<AppSettings, 'theme' | 'reducedMotion'>;
const appearanceKeys = ['theme', 'reducedMotion'] as const;

/** The appearance settings.json last held, to go back to when a save fails. */
let saved: Appearance = { theme: 'system', reducedMotion: 'system' };
/** The newest change to each setting, so the reply to an older one can't undo it. */
const newest = { theme: 0, reducedMotion: 0 };
let changes = 0;

interface SettingsState extends AppSettings {
  resolvedTheme: ThemeName;
  /** The last theme or motion change wasn't saved, and was undone. */
  saveFailed: boolean;
  set(patch: Partial<AppSettings>): Promise<void>;
}

const patchOf = (p: Partial<AppSettings>): SettingsPatch => ({
  theme: p.theme ?? null,
  reducedMotion: p.reducedMotion ?? null,
  inspectorWidth: p.inspectorWidth ?? null,
  themeMigrated: p.themeMigrated ?? null,
});

/**
 * Settings live in the host's settings.json (Sagaro app standard §6), not in localStorage.
 * The host applies the theme before first paint; this store mirrors the file for the page.
 */
export const useSettings = create<SettingsState>((set, get) => ({
  theme: 'system',
  reducedMotion: 'system',
  inspectorWidth: DEFAULT_INSPECTOR_WIDTH,
  themeMigrated: true,
  resolvedTheme: injected() ?? systemTheme(),
  saveFailed: false,
  async set(patch) {
    const before = get();
    const id = ++changes;
    const changed = appearanceKeys.filter((k) => patch[k] !== undefined);
    for (const k of changed) newest[k] = id;
    set({
      ...patch,
      resolvedTheme: patch.theme ? resolve(patch.theme) : before.resolvedTheme,
      saveFailed: changed.length ? false : before.saveFailed,
    });
    if (!rpc.connected) return;
    try {
      const result = await rpc.call('settings.set', patchOf(patch));
      saved = result;
      const now = get();
      const theme = newest.theme > id ? now.theme : result.theme;
      const reducedMotion = newest.reducedMotion > id ? now.reducedMotion : result.reducedMotion;
      set({ ...result, theme, reducedMotion, resolvedTheme: resolve(theme) });
    } catch {
      // The host applies motion only once it's saved, so go back rather than show a choice that isn't in use.
      // An inspector width that wasn't saved still applies for this session.
      const undo = changed.filter((k) => newest[k] === id);
      if (!undo.length) return;
      const now = get();
      const theme = undo.includes('theme') ? saved.theme : now.theme;
      const reducedMotion = undo.includes('reducedMotion') ? saved.reducedMotion : now.reducedMotion;
      set({ theme, reducedMotion, resolvedTheme: resolve(theme), saveFailed: true });
    }
  },
}));

function apply(theme: ThemeName) {
  document.documentElement.dataset.theme = theme;
  if (rpc.connected) void rpc.call('window.setTheme', { theme }).catch(() => {});
}

/** One-time carry-over of the theme saved by the pre-Sagaro build in this WebView2 profile. */
async function migrateTheme(settings: AppSettings) {
  if (settings.themeMigrated) return;
  let legacy: string | null = null;
  try {
    legacy = globalThis.localStorage?.getItem(LEGACY_THEME_KEY) ?? null;
  } catch {
    // Storage unavailable: nothing to migrate.
  }
  const theme = legacy === 'light' || legacy === 'dark' ? legacy : undefined;
  await useSettings.getState().set({ themeMigrated: true, ...(theme ? { theme } : {}) });
}

/** Loads settings from the host and keeps the page, and the host's chrome, in step with the theme. */
export async function initSettings() {
  useSettings.subscribe((s, prev) => s.resolvedTheme !== prev.resolvedTheme && apply(s.resolvedTheme));
  systemQuery()?.addEventListener('change', () => {
    if (useSettings.getState().theme === 'system') useSettings.setState({ resolvedTheme: systemTheme() });
  });
  if (!injected()) apply(useSettings.getState().resolvedTheme);
  if (!rpc.connected) return;
  try {
    const settings = await rpc.call('settings.get', {});
    saved = settings;
    useSettings.setState({ ...settings, resolvedTheme: resolve(settings.theme) });
    await migrateTheme(settings);
  } catch {
    // The defaults stay in place.
  }
}
