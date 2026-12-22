import type { EntityRef } from '../contracts.gen';
import { Chip } from '../components/Chip';
import { StatePill } from '../components/Sev';
import { uri } from '../entities';
import { useRpc } from '../state/queries';
import { NoteEditor, PinButtons } from './Pins';

export function RequestBody({ route }: { route: string }) {
  const path = route.split(' ').slice(1).join(' ');
  const { data, error } = useRpc('threads.groups', {
    groupBy: 'flat',
    state: 'all',
    search: path.replace(/\{id\}.*/, '') || path,
  });
  const threads = data?.groups.filter((g) => g.request === route) ?? [];
  const entity: EntityRef = { uri: uri.request(route), kind: 'request', label: route, detail: null };
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <h3 className="insp-title mono">{route}</h3>
          <PinButtons entity={entity} />
        </div>
        <p className="hint" style={{ margin: '6px 0 0' }}>
          {error
            ? `Couldn't read the threads: ${error.message}`
            : data
              ? `${threads.length} thread${threads.length === 1 ? '' : 's'} serving this request when the dump was taken.`
              : 'Loading…'}
        </p>
      </div>
      <NoteEditor entity={entity} />
      <div className="ib">
        {threads.map((g) => (
          <div key={g.key} style={{ display: 'flex', gap: 8, alignItems: 'center', padding: '4px 0' }}>
            <Chip
              entity={{ uri: uri.thread(g.threadIds[0]), kind: 'thread', label: `#${g.threadIds[0]}`, detail: null }}
            />
            <StatePill state={g.state} label={g.stateLabel} />
            <span
              className="mono"
              style={{
                color: 'var(--gauge-fg-2)',
                overflow: 'hidden',
                textOverflow: 'ellipsis',
                whiteSpace: 'nowrap',
              }}
            >
              {g.where}
            </span>
          </div>
        ))}
      </div>
    </>
  );
}
