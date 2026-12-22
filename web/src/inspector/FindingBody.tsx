import type { EntityRef, Finding } from '../contracts.gen';
import { Chip } from '../components/Chip';
import { Rich } from '../components/Rich';
import { Conf, Sev } from '../components/Sev';
import { uri } from '../entities';
import { useApp } from '../state/store';
import { PinButtons } from './Pins';

export function FindingBody({ id }: { id: string }) {
  const finding = useApp((s) => s.diagnosis?.findings.find((f) => f.id === id));
  if (!finding) return <div className="ih">Finding not found.</div>;
  return <FindingDetail f={finding} />;
}

export function FindingDetail({ f }: { f: Finding }) {
  const entity: EntityRef = { uri: uri.finding(f.id), kind: 'finding', label: f.title.replace(/`/g, ''), detail: null };
  return (
    <>
      <div className="ih">
        <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
          <Sev severity={f.severity} />
          <Conf confidence={f.confidence} />
          <PinButtons entity={entity} />
        </div>
        <h3 className="insp-title spaced">
          <Rich text={f.title} entities={f.evidence} />
        </h3>
        <p className="hint" style={{ margin: '4px 0 0' }}>
          <Rich text={f.why} entities={f.evidence} />
        </p>
      </div>
      <div className="ib">
        <span className="lbl">What this means</span>
        <p className="tight">
          <Rich text={f.whatItMeans} entities={f.evidence} />
        </p>
      </div>
      <div className="ib">
        <span className="lbl">What to do next</span>
        <ol className="tight steps-list">
          {f.nextSteps.map((s, i) => (
            <li key={i}>
              <Rich text={s} entities={f.evidence} />
            </li>
          ))}
        </ol>
      </div>
      <div className="ib">
        <span className="lbl">Evidence</span>
        <div className="ev">
          {f.evidence.map((e) => (
            <Chip key={e.uri} entity={e} />
          ))}
        </div>
      </div>
    </>
  );
}
