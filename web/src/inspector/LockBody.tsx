import type { EntityRef, WaitGraph } from '../contracts.gen';
import { Chip } from '../components/Chip';
import { Rich } from '../components/Rich';
import { Sev } from '../components/Sev';
import { shortType, uri } from '../entities';
import { navigate } from '../router';
import { useWaitGraph } from '../state/queries';
import { NoteEditor, PinButtons } from './Pins';

export function LockBody({ entityUri }: { entityUri: string }) {
  const { data, error } = useWaitGraph(false);
  const lock = data?.locks.find((l) => l.uri === entityUri);
  if (error) return <div className="ih">Couldn't read the locks: {error.message}</div>;
  if (!data) return <div className="ih">Loading…</div>;
  if (!lock) return <div className="ih">This lock isn't held or contended in the dump.</div>;
  const cycle = data.cycles.find((c) => c.locks.includes(entityUri));
  const entity: EntityRef = { uri: lock.uri, kind: 'lock', label: lock.name, detail: null };
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <h3 className="insp-title">▲ {lock.name}</h3>
          {lock.inCycle && <Sev severity="critical" label="In cycle" />}
          <PinButtons entity={entity} />
        </div>
        <dl className="kv">
          <dt>Owner</dt>
          <dd>{lock.ownerThread != null ? <Chip entity={refThread(lock.ownerThread, data)} /> : '—'}</dd>
          <dt>Acquired at</dt>
          <dd className="mono">{lock.acquiredAt ?? '—'}</dd>
          <dt>Object</dt>
          <dd>
            <Chip
              entity={{
                uri: uri.object(lock.address),
                kind: 'object',
                label: shortType(lock.typeName),
                detail: `0x${lock.address.toString(16)}`,
              }}
            />
          </dd>
          <dt>Recursion</dt>
          <dd className="mono">{lock.recursion}</dd>
        </dl>
      </div>
      <NoteEditor entity={entity} />
      <div className="ib">
        <span className="lbl">Waiting ({lock.waiters.length})</span>
        <div className="ev">
          {lock.waiters.length ? (
            lock.waiters.map((w) => <Chip key={w} entity={refThread(w, data)} />)
          ) : (
            <span className="hint">Nobody is waiting.</span>
          )}
        </div>
      </div>
      {cycle && (
        <div className="ib">
          <span className="lbl">Cycle</span>
          <p className="tight">
            <Rich text={cycle.explanation} entities={lockRefs(data)} />
          </p>
        </div>
      )}
      <div className="ib">
        <button className="g-btn" onClick={() => navigate('locks', lock.uri)}>
          Show in graph
        </button>
      </div>
    </>
  );
}

function refThread(id: number, graph: WaitGraph): EntityRef {
  const node = graph.nodes.find((n) => n.id === uri.thread(id));
  return { uri: uri.thread(id), kind: 'thread', label: `#${id}`, detail: node?.sub ?? null };
}

function lockRefs(graph: WaitGraph): EntityRef[] {
  return graph.locks.map((l) => ({ uri: l.uri, kind: 'lock', label: l.name, detail: null }));
}
