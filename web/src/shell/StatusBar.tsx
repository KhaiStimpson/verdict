import { seconds } from '../format';
import { useApp } from '../state/store';
import { McpButton } from './McpPanel';
import { SymbolsButton } from './SymbolsPanel';

/**
 * Counts, connection and background work (Std §3): worker, DAC, workspace, MCP and symbols
 * state, and analysis timing. No theme control: the theme is changed in Settings. Controls are
 * the compact 20px variant.
 */
export function StatusBar() {
  const worker = useApp((s) => s.worker);
  const dump = useApp((s) => s.dump);
  const diagnosis = useApp((s) => s.diagnosis);
  const error = useApp((s) => s.error);
  const reopenDump = useApp((s) => s.reopenDump);
  const workerLost = !!dump && worker?.state === 'exited' && !!worker.message;
  const running = diagnosis?.stages.find((s) => s.status === 'running');

  return (
    <footer className="g-statusbar statusbar">
      <McpButton />
      <SymbolsButton />
      {workerLost ? (
        <span role="alert" className="worker-lost" title={worker?.message ?? undefined}>
          Worker stopped{' '}
          <button className="g-btn compact" onClick={() => void reopenDump()}>
            Reopen dump
          </button>
        </span>
      ) : worker && worker.state !== 'exited' ? (
        <span>
          Worker {worker.architecture.toLowerCase()}, pid {worker.processId}
        </span>
      ) : (
        <span>No worker</span>
      )}
      {diagnosis?.dump.dacSource && <span>DAC {diagnosis.dump.dacSource}</span>}
      {dump && <span title={dump.workspacePath}>Workspace {dump.workspacePath.split(/[\\/]/).pop()}</span>}
      <span style={{ marginLeft: 'auto' }} role="status" aria-live="polite">
        {dump?.analysisError
          ? 'Analysis unavailable'
          : error && dump && !diagnosis?.complete
            ? 'Analysis failed'
            : diagnosis
              ? diagnosis.fromCache
                ? 'Analysis restored from workspace'
                : diagnosis.complete
                  ? `Analysis took ${seconds(diagnosis.seconds)}`
                  : `Analyzing: ${running?.label.toLowerCase() ?? '…'}${running?.fraction != null ? ` ${Math.round(running.fraction * 100)}%` : ''}`
              : ''}
      </span>
    </footer>
  );
}
