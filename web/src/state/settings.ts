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

interface SettingsState extends AppSettings {
  resolvedTheme: ThemeName;
  loaded: boolean;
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
  loaded: false,
  async set(patch) {
    const before = get();
    set({ ...patch, resolvedTheme: patch.theme ? resolve(patch.theme) : before.resolvedTheme });
    if (!rpc.connected) return;
    try {
      const saved = await rpc.call('settings.set', patchOf(patch));
      set({ ...saved, resolvedTheme: resolve(saved.theme) });
    } catch {
      // Not saved; the change still applies for this session.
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
  if (!rpc.connected) {
    useSettings.setState({ loaded: true });
    return;
  }
  try {
    const settings = await rpc.call('settings.get', {});
    useSettings.setState({ ...settings, resolvedTheme: resolve(settings.theme), loaded: true });
    await migrateTheme(settings);
  } catch {
    useSettings.setState({ loaded: true });
  }
}
