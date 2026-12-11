import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AppSettings, SettingsPatch } from '../contracts.gen';

const saved: AppSettings = { theme: 'system', reducedMotion: 'system', inspectorWidth: 360, themeMigrated: false };
const calls: { method: string; params: unknown }[] = [];
vi.mock('../rpc/client', () => ({
  rpc: {
    connected: true,
    call: vi.fn(async (method: string, params: SettingsPatch) => {
      calls.push({ method, params });
      if (method === 'settings.get') return { ...saved };
      if (method === 'settings.set')
        return {
          ...saved,
          theme: params.theme ?? saved.theme,
          themeMigrated: params.themeMigrated ?? saved.themeMigrated,
        };
      return {};
    }),
  },
}));

const storage = new Map<string, string>();
beforeEach(() => {
  calls.length = 0;
  storage.clear();
  vi.resetModules();
  vi.stubGlobal('localStorage', { getItem: (k: string) => storage.get(k) ?? null });
  vi.stubGlobal('document', { documentElement: { dataset: {} as Record<string, string> } });
});

describe('theme migration from the pre-Sagaro localStorage key', () => {
  it('carries a saved dark theme into settings.json once', async () => {
    storage.set('dumpdebugger.theme', 'dark');
    const { initSettings, useSettings } = await import('./settings');
    await initSettings();
    const set = calls.find((c) => c.method === 'settings.set');
    expect(set?.params).toMatchObject({ theme: 'dark', themeMigrated: true });
    expect(useSettings.getState().theme).toBe('dark');
  });

  it('only marks the migration done when nothing was saved', async () => {
    const { initSettings } = await import('./settings');
    await initSettings();
    const set = calls.find((c) => c.method === 'settings.set');
    expect(set?.params).toMatchObject({ theme: null, themeMigrated: true });
  });
});
