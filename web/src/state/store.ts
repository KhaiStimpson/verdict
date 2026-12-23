import { create } from 'zustand';
import type { Diagnosis, DumpOpened, Pin, ProgressNotification, WorkerStatus } from '../contracts.gen';
import { RpcError, rpc } from '../rpc/client';
import { navigate } from '../router';
import { samePath } from '../format';
import { queryClient } from './queries';

interface InspectorState {
  history: string[];
  index: number;
  open: boolean;
}

interface AppState {
  dump: DumpOpened | null;
  diagnosis: Diagnosis | null;
  worker: WorkerStatus | null;
  progress: ProgressNotification | null;
  opening: string | null;
  error: string | null;
  pins: Pin[];
  /** The pin or note that couldn't be saved. Apart from `error`, which reads as a failed analysis. */
  pinError: { uri: string; message: string } | null;
  inspector: InspectorState;
  paletteOpen: boolean;
  helpOpen: boolean;
  helpTab: 'keys' | 'glossary';
  glossaryFocus?: string;

  openDump(path: string, files?: File[]): Promise<void>;
  closeDump(): Promise<void>;
  /** Opens the same dump again in a fresh worker (after the worker stopped). */
  reopenDump(): Promise<void>;
  /** Runs analysis again after it failed or was cancelled; `force` re-runs a finished one. */
  retryAnalysis(force?: boolean): Promise<void>;
  inspect(uri: string): void;
  back(): void;
  forward(): void;
  closeInspector(): void;
  setPalette(open: boolean): void;
  setHelp(open: boolean): void;
  setPins(pins: Pin[]): void;
  clearError(): void;
  dismissPinError(): void;
  dismissWorkspaceNotice(): void;
}

let openRequest: AbortController | null = null;

export const useApp = create<AppState>((set, get) => ({
  dump: null,
  diagnosis: null,
  worker: null,
  progress: null,
  opening: null,
  error: null,
  pins: [],
  pinError: null,
  inspector: { history: [], index: -1, open: false },
  paletteOpen: false,
  helpOpen: false,
  helpTab: 'keys',

  async openDump(path, files) {
    openRequest?.abort();
    const request = new AbortController();
    openRequest = request;
    saveFocusedField();
    set({
      dump: null,
      opening: path || files?.[0]?.name || 'dump',
      error: null,
      diagnosis: null,
      progress: null,
      pins: [],
      pinError: null,
    });
    navigate('analyzing');
    try {
      const opened = await rpc.call('dump.open', { path, allowSymbolServer: false }, { files, signal: request.signal });
      if (request.signal.aborted) return;
      queryClient.clear();
      set({ dump: opened, opening: null, inspector: { history: [], index: -1, open: false } });
      const state = await rpc.call('analysis.get', {});
      if (request.signal.aborted) return;
      if (state.diagnosis) set({ diagnosis: state.diagnosis });
      if (opened.cachedAnalysis || state.diagnosis?.complete) navigate('diagnosis');
      const pins = await rpc.call('pins.list', {});
      if (!request.signal.aborted) set({ pins });
    } catch (e) {
      if (request.signal.aborted) return;
      set({ opening: null, error: e instanceof RpcError ? e.message : String(e) });
    } finally {
      if (openRequest === request) openRequest = null;
    }
  },

  async closeDump() {
    openRequest?.abort();
    openRequest = null;
    saveFocusedField();
    await rpc.call('analysis.cancel', {}).catch(() => {});
    await rpc.call('dump.close', {}).catch(() => {});
    queryClient.clear();
    set({
      dump: null,
      diagnosis: null,
      opening: null,
      error: null,
      progress: null,
      pins: [],
      pinError: null,
      inspector: { history: [], index: -1, open: false },
    });
    navigate('home');
  },

  async reopenDump() {
    const path = get().dump?.metadata.dumpPath;
    if (path) await get().openDump(path);
  },

  async retryAnalysis(force = false) {
    if (!get().dump) return;
    try {
      await rpc.call('analysis.restart', { force });
      queryClient.clear();
      set({ error: null, diagnosis: null, progress: null });
      navigate('analyzing');
    } catch (e) {
      set({ error: e instanceof RpcError ? e.message : String(e) });
    }
  },

  inspect(uri) {
    const { history, index, open } = get().inspector;
    // Remember what opened the inspector, so closing it can hand focus back (Std §3).
    if (!open && typeof document !== 'undefined' && document.activeElement instanceof HTMLElement)
      inspectorOpener = document.activeElement;
    if (history[index] === uri) {
      set({ inspector: { history, index, open: true } });
      return;
    }
    const next = [...history.slice(0, index + 1), uri].slice(-50);
    set({ inspector: { history: next, index: next.length - 1, open: true } });
  },
  back() {
    const i = get().inspector;
    if (i.index > 0) set({ inspector: { ...i, index: i.index - 1, open: true } });
  },
  forward() {
    const i = get().inspector;
    if (i.index < i.history.length - 1) set({ inspector: { ...i, index: i.index + 1, open: true } });
  },
  closeInspector() {
    set({ inspector: { ...get().inspector, open: false } });
    const opener = inspectorOpener;
    inspectorOpener = null;
    // Back to the row or link that opened it, unless focus has already moved somewhere useful.
    const active = typeof document !== 'undefined' ? document.activeElement : null;
    const lost = !active || active === document.body || !!active.closest('.insp');
    if (lost && opener?.isConnected) opener.focus();
  },
  setPalette(open) {
    set({ paletteOpen: open });
  },
  setHelp(open) {
    set({ helpOpen: open, helpTab: 'keys', glossaryFocus: undefined });
  },
  setPins(pins) {
    set({ pins });
  },
  clearError() {
    set({ error: null });
  },
  dismissPinError() {
    set({ pinError: null });
  },
  dismissWorkspaceNotice() {
    const { dump } = get();
    if (dump) set({ dump: { ...dump, workspaceNotice: null } });
  },
}));

/** A note being typed saves on blur. Do that while its own dump is still the open one. */
function saveFocusedField() {
  if (typeof document !== 'undefined' && document.activeElement instanceof HTMLTextAreaElement)
    document.activeElement.blur();
}

let inspectorOpener: HTMLElement | null = null;

// Server-pushed state.
rpc.on('analysis.updated', (d) => {
  // One last update from the dump that was just closed must not show up in the next one. With no dump
  // open yet nothing is lost by ignoring it: openDump asks for the analysis once the dump is open.
  const { dump } = useApp.getState();
  if (!dump || !samePath(dump.metadata.dumpPath, d.dump.path)) return;
  const wasComplete = useApp.getState().diagnosis?.complete;
  useApp.setState({ diagnosis: d });
  if (d.complete && !wasComplete) {
    queryClient.invalidateQueries();
    if (location.hash.startsWith('#/analyzing')) navigate('diagnosis');
  }
});
rpc.on('worker.status', (w) =>
  useApp.setState((s) => ({
    worker: w,
    error: w.state === 'exited' && w.message ? w.message : s.error,
  })),
);
rpc.on('dump.progress', (p) => useApp.setState({ progress: p }));
rpc.on('analysis.failed', (failure) => useApp.setState({ error: failure.message }));
