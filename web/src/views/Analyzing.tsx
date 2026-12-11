import type { CSSProperties } from 'react';
import type { StageStatus } from '../contracts.gen';
import { bytes, fileName, primaryRuntime, seconds } from '../format';
import { navigate } from '../router';
import { useApp } from '../state/store';
import { toneColor } from '../components/Sev';

/** Each stage's status as a word, so the list reads the same without colour (Std §9). */
const statusWord: Record<StageStatus, string> = {
  pending: 'Waiting',
  running: 'Running',
  done: 'Done',
  skipped: 'Skipped',
  failed: 'Failed',
};

/** Named stages, never a bare spinner (P6). Threads are explorable as soon as their stage is done. */
export function Analyzing() {
  const dump = useApp((s) => s.dump);
  const opening = useApp((s) => s.opening);
  const progress = useApp((s) => s.progress);
  const diagnosis = useApp((s) => s.diagnosis);
  const closeDump = useApp((s) => s.closeDump);
  const reopenDump = useApp((s) => s.reopenDump);
  const retryAnalysis = useApp((s) => s.retryAnalysis);
  const workerGone = useApp((s) => s.worker?.state === 'exited');
  const error = useApp((s) => s.error) ?? dump?.analysisError;

  const stages = diagnosis?.stages ?? [];
  const done = stages.filter((s) => s.status === 'done').length;
  const running = stages.find((s) => s.status === 'running');
  const fraction = stages.length ? (done + (running?.fraction ?? 0)) / stages.length : 0.03;
  const md = dump?.metadata;
  const threadsReady = stages.some((s) => s.id === 'threads' && s.status === 'done');

  return (
    <div className="view on anz">
      <div className="steps">
        <div className="lbl" id="anz-label">
          Analyzing {md ? fileName(md.dumpPath) : opening ? fileName(opening) : ''}
        </div>
        <h2 className="anz-h">
          {error
            ? 'Analysis failed'
            : md
              ? `Reading ${bytes(md.fileSizeBytes)} · ${diagnosis?.dump.runtime ?? primaryRuntime(md)?.productVersion ?? ''} ${md.architecture}`
              : (progress?.stage ?? 'Starting worker…')}
        </h2>
        {error ? (
          <div role="alert" className="anz-error">
            {error}
          </div>
        ) : (
          <div
            className="g-progress anz-prog"
            role="progressbar"
            aria-labelledby="anz-label"
            aria-valuenow={Math.round(fraction * 100)}
            aria-valuemin={0}
            aria-valuemax={100}
            style={{ '--g-value': `${Math.max(3, fraction * 100)}%` } as CSSProperties}
          >
            <span />
          </div>
        )}
        {!error && (
          <div className="anz-note">
            {threadsReady
              ? 'You can start exploring threads now. Heap findings will appear as they finish.'
              : (progress?.detail ?? 'Matching the dump to a worker of the same bitness and loading the runtime.')}
          </div>
        )}
        {!error && stages.length === 0 && (
          <div className="step running" aria-current="step">
            <span className="st">{statusWord.running}</span>
            <span>{progress?.stage ?? 'Opening dump'}</span>
            <span className="t">—</span>
          </div>
        )}
        {stages.map((s) => (
          <div key={s.id} className={`step ${s.status}`} aria-current={s.status === 'running' ? 'step' : undefined}>
            <span className="st">{statusWord[s.status]}</span>
            <span className="sl">
              {s.label}
              {s.detail && (
                <>
                  {' · '}
                  {s.tone === 'neutral' || s.tone === 'ok' ? (
                    <span className="sd">{s.detail}</span>
                  ) : (
                    <b style={{ color: toneColor[s.tone] }}>{s.detail}</b>
                  )}
                </>
              )}
            </span>
            <span className="t">{s.status === 'pending' ? '—' : seconds(s.seconds)}</span>
          </div>
        ))}
        <div className="anz-actions">
          {!error && (
            <button className="g-btn g-btn--primary" disabled={!threadsReady} onClick={() => navigate('diagnosis')}>
              See early findings
            </button>
          )}
          {error && dump && !dump.analysisError && (
            <button className="g-btn g-btn--primary" onClick={() => void (workerGone ? reopenDump() : retryAnalysis())}>
              {workerGone ? 'Reopen dump' : 'Retry analysis'}
            </button>
          )}
          <button className="g-btn g-btn--ghost" onClick={() => void closeDump()}>
            {error ? 'Close dump' : 'Cancel'}
          </button>
        </div>
      </div>
    </div>
  );
}
