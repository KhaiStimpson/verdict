import { QueryClientProvider } from '@tanstack/react-query';
import { lazy, Suspense, useEffect } from 'react';
import { ContextMenuProvider } from './components/ContextMenu';
import { Loading } from './components/Loading';
import { refFor } from './entities';
import { rpc } from './rpc/client';
import { fileName } from './format';
import { dumpFreeViews, navigate, productName, useRoute, viewLabels, type View } from './router';
import { Help } from './shell/Help';
import { InspectorColumn } from './shell/InspectorColumn';
import { cycleRegion, keyIntent } from './shell/keys';
import { Palette } from './shell/Palette';
import { PinNotice } from './shell/PinNotice';
import { Rail } from './shell/Rail';
import { StatusBar } from './shell/StatusBar';
import { Titlebar } from './shell/Titlebar';
import { WorkspaceNotice } from './shell/WorkspaceNotice';
import { usePins } from './state/pins';
import { queryClient } from './state/queries';
import { useApp } from './state/store';
import { About } from './views/About';
import { Analyzing } from './views/Analyzing';
import { Compare } from './views/Compare';
import { Diagnosis } from './views/Diagnosis';
import { Home } from './views/Home';
import { Memory } from './views/Memory';
import { Objects } from './views/Objects';
import { Report } from './views/Report';
import { Settings } from './views/Settings';
import { Threads } from './views/Threads';
import { DebugOverlay } from './debug/DebugOverlay';
import { recordEvent, useDiagnostics } from './debug/diagnostics';

// React Flow + ELK are most of the bundle; load them when the Locks view is first opened.
const Locks = lazy(() => import('./views/Locks').then((m) => ({ default: m.Locks })));

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <ContextMenuProvider>
        <Shell />
      </ContextMenuProvider>
    </QueryClientProvider>
  );
}

function Shell() {
  const { view } = useRoute();
  const dump = useApp((s) => s.dump);
  useGlobalKeys();

  useEffect(() => {
    const onError = (event: ErrorEvent) => recordEvent('web', 'error', event.message, true);
    const onRejection = (event: PromiseRejectionEvent) =>
      recordEvent('web', 'unhandled rejection', String(event.reason), true);
    window.addEventListener('error', onError);
    window.addEventListener('unhandledrejection', onRejection);
    return () => {
      window.removeEventListener('error', onError);
      window.removeEventListener('unhandledrejection', onRejection);
    };
  }, []);

  useEffect(() => {
    rpc.call('app.info', {}).then((info) => {
      if (info.startupDumpPath) void useApp.getState().openDump(info.startupDumpPath);
    });
  }, []);

  // The window title (taskbar, Alt+Tab) follows the page title: the host copies it across.
  const dumpPath = dump?.metadata.dumpPath;
  useEffect(() => {
    document.title = dumpPath ? `${fileName(dumpPath)} — ${productName}` : productName;
  }, [dumpPath]);

  // Dump-bound views make no sense without a dump: send the user home.
  useEffect(() => {
    if (!dump && !dumpFreeViews.includes(view) && !useApp.getState().opening) navigate('home');
  }, [dump, view]);

  return (
    <div className="win">
      <Titlebar />
      <WorkspaceNotice />
      <PinNotice />
      <div className="body">
        <Rail />
        <main className="main" id="main">
          <h1 className="g-sr-only">
            {productName} · {viewLabels[view]}
          </h1>
          <InspectorColumn>
            <CurrentView view={view} />
          </InspectorColumn>
        </main>
      </div>
      <StatusBar />
      <DebugOverlay />
      {/* Modal layers sit outside <main> so their scrim covers the title bar and rail too. */}
      <Palette />
      <Help />
    </div>
  );
}

function CurrentView({ view }: { view: View }) {
  switch (view) {
    case 'home':
      return <Home />;
    case 'analyzing':
      return <Analyzing />;
    case 'diagnosis':
      return <Diagnosis />;
    case 'threads':
      return <Threads />;
    case 'locks':
      return (
        <Suspense
          fallback={
            <div className="view on loading-view">
              <Loading loading label="Loading the lock graph…" />
            </div>
          }
        >
          <Locks />
        </Suspense>
      );
    case 'memory':
      return <Memory />;
    case 'objects':
      return <Objects />;
    case 'report':
      return <Report />;
    case 'compare':
      return <Compare />;
    case 'settings':
      return <Settings />;
    case 'about':
      return <About />;
  }
}

function useGlobalKeys() {
  const pins = usePins();
  useEffect(() => {
    let pendingG = 0;
    const onKey = (e: KeyboardEvent) => {
      const s = useApp.getState();
      const intent = keyIntent(e, pendingG, Date.now(), !!s.dump);
      if (!intent) return;
      switch (intent.type) {
        case 'diagnostics':
          e.preventDefault();
          useDiagnostics.getState().toggle();
          return;
        case 'settings':
          e.preventDefault();
          s.setPalette(false);
          navigate('settings');
          return;
        case 'palette':
          e.preventDefault();
          s.setPalette(!s.paletteOpen);
          return;
        case 'open':
          e.preventDefault();
          void rpc.call('dump.pick', {}).then((p) => {
            if (p.path) void s.openDump(p.path);
          });
          return;
        case 'report':
          e.preventDefault();
          navigate('report');
          return;
        case 'escape':
          if (useDiagnostics.getState().visible) useDiagnostics.getState().toggle();
          else if (s.paletteOpen) s.setPalette(false);
          else if (s.helpOpen) s.setHelp(false);
          else if (s.inspector.open) s.closeInspector();
          return;
        case 'region':
          // F6 does nothing while a modal layer has focus.
          if (s.paletteOpen || s.helpOpen) return;
          e.preventDefault();
          cycleRegion(intent.back);
          return;
        case 'help':
          s.setHelp(!s.helpOpen);
          return;
        case 'chord':
          pendingG = Date.now();
          return;
        case 'go':
          pendingG = 0;
          navigate(intent.view);
          return;
        case 'pin': {
          const current = s.inspector.open ? s.inspector.history[s.inspector.index] : undefined;
          if (!current) return;
          if (pins.isPinned(current)) void pins.unpin(current);
          else
            void pins.pin(
              refFor(
                current,
                s.diagnosis?.findings.flatMap((f) => f.evidence),
              ),
            );
        }
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [pins]);
}
