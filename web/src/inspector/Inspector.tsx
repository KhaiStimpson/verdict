import { useEffect } from 'react';
import { fallbackLabel, keyOf, kindOf, threadIdOf } from '../entities';
import { useApp } from '../state/store';
import { ThreadBody } from './ThreadBody';
import { LockBody } from './LockBody';
import { RequestBody } from './RequestBody';
import { FindingBody } from './FindingBody';
import { TypeBody } from './TypeBody';
import { ObjectBody } from './ObjectBody';

/**
 * The shared right-hand inspector. Any chip anywhere opens its entity here instead of
 * navigating away; Alt+←/→ walk the history.
 */
export function Inspector() {
  const { history, index, open } = useApp((s) => s.inspector);
  const back = useApp((s) => s.back);
  const forward = useApp((s) => s.forward);
  const close = useApp((s) => s.closeInspector);
  const current = history[index];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.altKey && e.key === 'ArrowLeft') back();
      if (e.altKey && e.key === 'ArrowRight') forward();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [back, forward]);

  // Kept mounted and toggled with hidden, so it slides in with the Gauge panel motion.
  return (
    <aside className="insp g-panel" aria-label="Inspector" hidden={!open || !current}>
      <div className="insp-nav">
        <button
          className="g-btn g-btn--ghost"
          onClick={back}
          disabled={index <= 0}
          aria-label="Back (Alt+Left)"
          title="Back (Alt+←)"
        >
          ←
        </button>
        <button
          className="g-btn g-btn--ghost"
          onClick={forward}
          disabled={index >= history.length - 1}
          aria-label="Forward (Alt+Right)"
          title="Forward (Alt+→)"
        >
          →
        </button>
        <span className="crumb">{current ? fallbackLabel(current) : ''}</span>
        <button
          className="g-btn g-btn--ghost"
          style={{ marginLeft: 'auto' }}
          onClick={close}
          aria-label="Close inspector"
        >
          ✕
        </button>
      </div>
      {current && <EntityBody key={current} entityUri={current} />}
    </aside>
  );
}

function EntityBody({ entityUri }: { entityUri: string }) {
  switch (kindOf(entityUri)) {
    case 'thread':
      return <ThreadBody id={threadIdOf(entityUri)!} />;
    case 'lock':
      return <LockBody entityUri={entityUri} />;
    case 'request':
      return <RequestBody route={keyOf(entityUri)} />;
    case 'finding':
      return <FindingBody id={keyOf(entityUri)} />;
    case 'type':
      return <TypeBody name={keyOf(entityUri)} />;
    default:
      return <ObjectBody entityUri={entityUri} />;
  }
}
