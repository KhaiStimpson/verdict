import { refFor, shortType, uri } from '../entities';
import { navigate } from '../router';
import { PinButtons } from './Pins';

export function TypeBody({ name }: { name: string }) {
  const entity = refFor(uri.type(name));
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <h3 className="insp-title mono">◆ {shortType(name)}</h3>
          <PinButtons entity={entity} />
        </div>
        <p className="mono tight break quiet">{name}</p>
      </div>
      <div className="ib">
        <button className="g-btn" onClick={() => navigate('memory', name)}>
          Show instances in Memory
        </button>
      </div>
    </>
  );
}
