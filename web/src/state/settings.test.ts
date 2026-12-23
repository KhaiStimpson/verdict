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

/** Makes the next settings.set calls answer in turn: a saved result, or a failure. */
async function answers(...replies: (Partial<AppSettings> | Error)[]) {
  const { rpc } = await import('../rpc/client');
  for (const reply of replies)
    vi.mocked(rpc.call).mockImplementationOnce(async () => {
      if (reply instanceof Error) throw reply;
      return { ...saved, ...reply };
    });
}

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

describe('a change that cannot be saved', () => {
  const busy = new Error('The process cannot access the file.');

  it('goes back to the saved choice and says so', async () => {
    const { useSettings } = await import('./settings');
    const { set } = useSettings.getState();
    await answers({ theme: 'dark' }, busy, busy);
    await set({ theme: 'dark' });
    const change = set({ theme: 'light' });
    expect(useSettings.getState()).toMatchObject({ theme: 'light', saveFailed: false });
    await change;
    expect(useSettings.getState()).toMatchObject({ theme: 'dark', resolvedTheme: 'dark', saveFailed: true });
    await set({ reducedMotion: 'on' });
    expect(useSettings.getState()).toMatchObject({ theme: 'dark', reducedMotion: 'system', saveFailed: true });
  });

  it('stops saying so once a later change is saved', async () => {
    const { useSettings } = await import('./settings');
    const { set } = useSettings.getState();
    await answers(busy, { theme: 'light' });
    await set({ theme: 'light' });
    await set({ theme: 'light' });
    expect(useSettings.getState()).toMatchObject({ theme: 'light', saveFailed: false });
  });

  it('lets only the last of several quick changes decide', async () => {
    const { useSettings } = await import('./settings');
    const { set } = useSettings.getState();
    await answers(busy, { theme: 'dark' }, { theme: 'light' });
    await Promise.all([set({ theme: 'light' }), set({ theme: 'dark' }), set({ theme: 'light' })]);
    expect(useSettings.getState()).toMatchObject({ theme: 'light', saveFailed: false });
  });

  it('still says so when a quick change to the other setting is saved', async () => {
    const { useSettings } = await import('./settings');
    const { set } = useSettings.getState();
    await answers(busy, { reducedMotion: 'on' });
    await Promise.all([set({ theme: 'light' }), set({ reducedMotion: 'on' })]);
    expect(useSettings.getState()).toMatchObject({ theme: 'system', reducedMotion: 'on', saveFailed: true });
  });
});
