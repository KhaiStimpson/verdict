import type { EntityRef } from '../contracts.gen';
import { Chip } from '../components/Chip';
import { StatePill } from '../components/Sev';
import { Loading } from '../components/Loading';
import { uri } from '../entities';
import { navigate } from '../router';
import { useRpc } from '../state/queries';
import { StackView } from './StackView';
import { NoteEditor, PinButtons } from './Pins';

export function ThreadBody({ id }: { id: number }) {
  const { data: t, isLoading, error } = useRpc('threads.get', { id });
  if (isLoading) return <Loading loading className="ih" label={`Loading thread #${id}…`} />;
  if (error || !t)
    return (
      <div className="ih">
        Couldn't read thread #{id}: {String(error)}
      </div>
    );
  const s = t.thread;
  const entity: EntityRef = { uri: uri.thread(id), kind: 'thread', label: `#${id}`, detail: s.request };
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <h3 className="insp-title">Thread #{id}</h3>
          <StatePill state={s.state} label={s.stateLabel} />
          <PinButtons entity={entity} />
        </div>
        <dl className="kv">
          <dt>Serving</dt>
          <dd className="mono" style={{ color: s.request ? undefined : 'var(--gauge-fg-3)' }}>
            {s.request ?? '—'}
          </dd>
          <dt>Where</dt>
          <dd className="mono">{s.where ?? '—'}</dd>
          <dt>Holds</dt>
          <dd className="ev" style={{ marginTop: 0 }}>
            {t.holds.length ? t.holds.map((h) => <Chip key={h.uri} entity={h} />) : '—'}
          </dd>
          <dt>Waiting for</dt>
          <dd>
            {t.waitingFor ? (
              <span className="ev" style={{ marginTop: 0, alignItems: 'center' }}>
                <Chip entity={t.waitingFor} />
                {t.waitingForOwner && (
                  <>
                    owned by <Chip entity={t.waitingForOwner} />
                  </>
                )}
              </span>
            ) : (
              '—'
            )}
          </dd>
          <dt>Thread</dt>
          <dd className="mono" style={{ color: 'var(--gauge-fg-2)' }}>
            managed {id} · OS 0x{s.osId.toString(16)}
            {s.exception ? ` · ${s.exception}` : ''}
          </dd>
        </dl>
        {(t.holds.length > 0 || t.waitingFor) && (
          <button className="g-btn" style={{ marginTop: 12 }} onClick={() => navigate('locks', uri.thread(id))}>
            Show in graph
          </button>
        )}
      </div>
      <NoteEditor entity={entity} />
      <div className="ib">
        <StackView frames={t.frames} />
      </div>
      {t.stackObjects.length > 0 && (
        <div className="ib">
          <span className="lbl">Objects on stack</span>
          <div className="ev">
            {t.stackObjects.map((o) => (
              <Chip key={o.uri} entity={o} />
            ))}
          </div>
        </div>
      )}
      {t.sameStack.length > 0 && (
        <div className="ib">
          <span className="lbl">Same stack ({t.sameStack.length})</span>
          <div className="ev">
            {t.sameStack.slice(0, 24).map((x) => (
              <Chip key={x} entity={{ uri: uri.thread(x), kind: 'thread', label: `#${x}`, detail: null }} />
            ))}
          </div>
        </div>
      )}
    </>
  );
}
