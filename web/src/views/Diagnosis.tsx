import { useEffect, useMemo, useRef, useState } from 'react';
import type { Finding, Symptom } from '../contracts.gen';
import { Chip } from '../components/Chip';
import { plain, Rich } from '../components/Rich';
import { Conf, Sev, toneColor } from '../components/Sev';
import { refFor, uri } from '../entities';
import { useWaitGraph } from '../inspector/Inspector';
import { SidePanel } from '../shell/InspectorColumn';
import { navigate } from '../router';
import { usePins } from '../state/pins';
import { useApp } from '../state/store';
import { MiniWaitGraph } from './MiniWaitGraph';

const symptoms: { id: Symptom | 'all'; label: string }[] = [
  { id: 'all', label: 'Not sure' },
  { id: 'hang', label: 'Hang / timeouts' },
  { id: 'highMemory', label: 'High memory' },
  { id: 'crash', label: 'Crash' },
  { id: 'slowCpu', label: 'Slow / high CPU' },
];

/** What's wrong, and what do I do? Verdict → evidence → raw, top to bottom (P1). */
export function Diagnosis() {
  const diagnosis = useApp((s) => s.diagnosis);
  const inspected = useApp((s) => (s.inspector.open ? s.inspector.history[s.inspector.index] : undefined));
  const [symptom, setSymptom] = useState<Symptom | 'all'>('all');
  const [open, setOpen] = useState<Set<string> | null>(null);

  const ranked = useMemo(() => {
    const list = diagnosis?.findings ?? [];
    if (symptom === 'all') return list.map((f) => ({ f, match: true }));
    return [...list]
      .map((f) => ({ f, match: f.symptoms.includes(symptom) }))
      .sort((a, b) => Number(b.match) - Number(a.match) || b.f.score - a.f.score);
  }, [diagnosis, symptom]);
  const [focus, setFocus] = useState(-1);

  // Keyboard parity: J/K move between findings, Enter expands or collapses the focused one.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const s = useApp.getState();
      const typing = e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement;
      if (typing || e.ctrlKey || e.altKey || e.metaKey || s.paletteOpen || s.helpOpen) return;
      const k = e.key.toLowerCase();
      if (k === 'j' || k === 'k') {
        e.preventDefault();
        setFocus((f) => Math.max(0, Math.min(ranked.length - 1, f + (k === 'j' ? 1 : -1))));
      } else if (e.key === 'Enter' && focus >= 0 && ranked[focus]) {
        const id = ranked[focus].f.id;
        setOpen((prev) => {
          const next = new Set(prev ?? (ranked[0] ? [ranked[0].f.id] : []));
          if (next.has(id)) next.delete(id);
          else next.add(id);
          return next;
        });
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [ranked, focus]);

  if (!diagnosis) {
    return (
      <div className="view on" style={{ placeItems: 'center' }}>
        <p style={{ color: 'var(--gauge-fg-3)' }}>Waiting for the first analysis results…</p>
      </div>
    );
  }

  const openSet = open ?? new Set(ranked[0] ? [ranked[0].f.id] : []);
  const toggle = (id: string) => {
    const next = new Set(openSet);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setOpen(next);
  };
  const v = diagnosis.verdict;

  return (
    <div className="view on diag">
      <div className="scroll">
        <div className={`verdict v-${v.severity}`}>
          <Sev severity={v.severity} confidence={v.confidence} />
          <h2>{v.headline}</h2>
          <p>
            <Rich text={v.body} entities={v.entities} />
          </p>
          {!diagnosis.complete && (
            <p className="conf" style={{ marginTop: 8 }}>
              Deeper analyzers are still running; findings may be added.
            </p>
          )}
        </div>
        <div className="vitals">
          {diagnosis.vitals.map((vt) => (
            <div className="vital" key={vt.key}>
              <div className="lbl">{vt.label}</div>
              <div
                className="v"
                style={{ color: vt.tone === 'critical' || vt.tone === 'warning' ? toneColor[vt.tone] : undefined }}
              >
                {vt.value}
              </div>
              <div className="d">{vt.detail}</div>
            </div>
          ))}
        </div>
        <div className="symp">
          What were you seeing?
          <div className="g-seg" role="group" aria-label="What were you seeing?">
            {symptoms.map((s) => (
              <button
                key={s.id}
                aria-pressed={symptom === s.id}
                onClick={() => {
                  setSymptom(s.id);
                  const first =
                    s.id === 'all'
                      ? diagnosis.findings[0]
                      : diagnosis.findings
                          .filter((f) => f.symptoms.includes(s.id as Symptom))
                          .sort((a, b) => b.score - a.score)[0];
                  setOpen(new Set(first ? [first.id] : []));
                }}
              >
                {s.label}
              </button>
            ))}
          </div>
        </div>
        <div className="finds">
          {ranked.length === 0 && (
            <div className="find">
              <div className="fh" style={{ cursor: 'default' }}>
                <Sev severity="ok" />
                <div>
                  <h3>No findings</h3>
                  <div className="why">None of the analyzers found anything worth reporting in this dump.</div>
                </div>
                <span />
              </div>
            </div>
          )}
          {ranked.map(({ f, match }, i) => (
            <FindingCard
              key={f.id}
              f={f}
              open={openSet.has(f.id)}
              dim={!match}
              focused={i === focus}
              current={!!inspected && openSet.has(f.id) && f.evidence.some((e) => e.uri === inspected)}
              onToggle={() => toggle(f.id)}
            />
          ))}
        </div>
        <SidePanel label="Deadlock, requests and pins">
          <Side />
        </SidePanel>
      </div>
    </div>
  );
}

function FindingCard(props: {
  f: Finding;
  open: boolean;
  dim: boolean;
  focused: boolean;
  /** The inspector shows a piece of this finding's evidence: the finding is current. */
  current: boolean;
  onToggle(): void;
}) {
  const { f, open, dim, focused, current, onToggle } = props;
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (focused) ref.current?.scrollIntoView({ block: 'nearest' });
  }, [focused]);
  const pins = usePins();
  const entity = { uri: uri.finding(f.id), kind: 'finding' as const, label: f.title.replace(/`/g, ''), detail: null };
  const pinned = pins.isPinned(entity.uri);
  const copy = () => {
    const text = [
      plain(f.title, f.evidence).replace(/`/g, ''),
      '',
      plain(f.whatItMeans, f.evidence),
      '',
      'What to do next:',
      ...f.nextSteps.map((s, i) => `${i + 1}. ${plain(s, f.evidence)}`),
    ].join('\n');
    void navigator.clipboard?.writeText(text);
  };

  return (
    <div
      ref={ref}
      className={`find ${open ? 'open' : ''} ${focused ? 'focus' : ''} ${current ? 'is-current' : ''}`}
      style={{ opacity: dim ? 0.45 : 1 }}
    >
      {/* The whole header toggles on click; the keyboard/AT control is the title button, so
          chips in the "why" line stay separately focusable (no nested interactive controls). */}
      <div className="fh" onClick={onToggle}>
        <Sev severity={f.severity} />
        <div>
          <h3>
            <button
              type="button"
              className="fh-title"
              aria-expanded={open}
              onClick={(e) => {
                e.stopPropagation();
                onToggle();
              }}
            >
              <Rich text={f.title} entities={f.evidence} terms={false} />
            </button>
          </h3>
          <div className="why">
            <Rich text={f.why} entities={f.evidence} />
          </div>
        </div>
        <Conf confidence={f.confidence} />
      </div>
      {open && (
        <div className="fb">
          <div className="cols">
            <div>
              <div className="lbl">What this means</div>
              <p style={{ margin: '6px 0 0' }}>
                <Rich text={f.whatItMeans} entities={f.evidence} />
              </p>
              <div className="lbl" style={{ marginTop: 14 }}>
                Evidence
              </div>
              <div className="ev">
                {f.evidence.map((e) => (
                  <Chip key={e.uri} entity={e} suffix={e.kind === 'thread' && e.detail ? ` ${e.detail}` : undefined} />
                ))}
              </div>
            </div>
            <div>
              <div className="lbl">What to do next</div>
              <ol>
                {f.nextSteps.map((s, i) => (
                  <li key={i}>
                    <Rich text={s} entities={f.evidence} />
                  </li>
                ))}
              </ol>
              <div style={{ marginTop: 12, display: 'flex', gap: 8 }}>
                {f.visual === 'waitGraph' && (
                  <button className="g-btn" onClick={() => navigate('locks')}>
                    Show graph
                  </button>
                )}
                {f.visual === 'heap' && (
                  <button className="g-btn" onClick={() => navigate('memory')}>
                    Show memory
                  </button>
                )}
                <button
                  className="g-btn"
                  onClick={() => (pinned ? pins.unpin(entity.uri) : pins.pin(entity))}
                  aria-pressed={pinned}
                >
                  {pinned ? 'Pinned' : 'Pin'}
                </button>
                <button className="g-btn g-btn--ghost" onClick={copy}>
                  Copy finding
                </button>
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

function Side() {
  const diagnosis = useApp((s) => s.diagnosis)!;
  const pins = usePins();
  const inspect = useApp((s) => s.inspect);
  const graph = useWaitGraph(false);
  const cycle = graph.data?.cycles[0];

  return (
    <div className="side">
      {cycle && graph.data && (
        <div className="blk">
          <div className="lbl">The deadlock at a glance</div>
          <MiniWaitGraph graph={graph.data} cycle={cycle} />
          <div style={{ fontSize: 12, color: 'var(--gauge-fg-3)', marginTop: 6 }}>
            — owns · <span style={{ color: 'var(--gauge-crit)' }}>- - waits for</span>
          </div>
        </div>
      )}
      <div className="blk">
        <div className="lbl">Busiest requests</div>
        {diagnosis.busiestRequests.length ? (
          <div className="kv" style={{ gridTemplateColumns: '1fr auto' }}>
            {diagnosis.busiestRequests.map((r) => (
              <FragmentRow key={r.route} route={r.route} n={r.threads} onClick={() => inspect(uri.request(r.route))} />
            ))}
          </div>
        ) : (
          <p className="conf" style={{ margin: '6px 0 0' }}>
            No HTTP requests found on thread stacks.
          </p>
        )}
      </div>
      <div className="blk">
        <div className="lbl">Pinned ({pins.pins.length})</div>
        {pins.pins.length === 0 && (
          <p className="conf" style={{ margin: '6px 0 0' }}>
            Pin threads, locks, objects or findings to collect them for the report. Right-click any chip, or press{' '}
            <span className="g-kbd">P</span>.
          </p>
        )}
        {pins.pins.map((p) => (
          <div className="pin" key={p.uri}>
            <Chip entity={refFor(p.uri, [{ uri: p.uri, kind: p.kind, label: p.label, detail: null }])} />
            <span className="note">{p.note || <i style={{ color: 'var(--gauge-fg-3)' }}>No note</i>}</span>
          </div>
        ))}
      </div>
    </div>
  );
}

function FragmentRow({ route, n, onClick }: { route: string; n: number; onClick(): void }) {
  return (
    <>
      <button className="g-entity" onClick={onClick}>
        {route}
      </button>
      <b style={{ color: 'var(--gauge-fg-0)' }}>{n}</b>
    </>
  );
}
