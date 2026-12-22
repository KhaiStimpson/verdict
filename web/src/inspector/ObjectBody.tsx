import { addressOf, refFor, shortType } from '../entities';
import { navigate } from '../router';
import { useRpc } from '../state/queries';
import { NoteEditor, PinButtons } from './Pins';

export function ObjectBody({ entityUri }: { entityUri: string }) {
  const address = addressOf(entityUri)!;
  const { data: o, error } = useRpc('objects.inspect', { address, elementOffset: 0, elementLimit: 10 });
  const roots = useRpc('objects.roots', { address, mode: 'shortest', maxPaths: 1 });
  const entity = { ...refFor(entityUri), label: o?.identity ?? refFor(entityUri).label };
  const root = roots.data?.paths[0]?.root;
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <h3 className="insp-title">● {o?.identity ?? 'Object'}</h3>
          <PinButtons entity={entity} />
        </div>
        <p className="mono" style={{ color: 'var(--gauge-fg-2)', margin: '6px 0 0', wordBreak: 'break-all' }}>
          0x{address.toString(16)}
          {o ? ` · ${shortType(o.typeName)} · ${o.generation} · ${o.size.toLocaleString('en-US')} B` : ''}
        </p>
        {error && <p className="hint">{String((error as Error).message ?? error)}</p>}
      </div>
      <NoteEditor entity={entity} />
      {o && (o.fields.length > 0 || o.elements) && (
        <div className="ib">
          <span className="lbl">{o.fields.length ? 'Fields' : 'Elements'}</span>
          <dl className="kv" style={{ gridTemplateColumns: '120px 1fr' }}>
            {(o.fields.length ? o.fields : (o.elements ?? [])).slice(0, 10).map((f) => (
              <div key={f.name} style={{ display: 'contents' }}>
                <dt className="mono">{f.name}</dt>
                <dd
                  className="mono"
                  style={{
                    color:
                      f.kind === 'string'
                        ? 'var(--gauge-val-str)'
                        : f.kind === 'null'
                          ? 'var(--gauge-fg-3)'
                          : 'var(--gauge-code)',
                  }}
                >
                  {f.display}
                  {f.note ? ` — ${f.note}` : ''}
                </dd>
              </div>
            ))}
          </dl>
        </div>
      )}
      {root && (
        <div className="ib">
          <span className="lbl">Kept alive by</span>
          <p className="tight mono">{root.label}</p>
        </div>
      )}
      <div className="ib">
        <button className="g-btn g-btn--primary" onClick={() => navigate('objects', `0x${address.toString(16)}`)}>
          Open in object explorer
        </button>
      </div>
    </>
  );
}
