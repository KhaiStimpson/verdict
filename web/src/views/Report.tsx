import { useEffect, useMemo, useState } from 'react';
import { Chip } from '../components/Chip';
import { refFor } from '../entities';
import { buildReport, defaultSections, type ReportSections } from '../report/report';
import { rpc } from '../rpc/client';
import { navigate, useRoute } from '../router';
import { SidePanel } from '../shell/InspectorColumn';
import { usePins } from '../state/pins';
import { useRpc } from '../state/queries';
import { useApp } from '../state/store';
import type { ThemeName } from '../styles/tokens';

const toggles: { key: keyof ReportSections; label: string }[] = [
  { key: 'verdict', label: 'Verdict & vitals' },
  { key: 'findings', label: 'Findings (warning+)' },
  { key: 'infoFindings', label: 'Info findings too' },
  { key: 'pins', label: 'Pins & notes' },
  { key: 'threads', label: 'Full thread groups' },
  { key: 'heap', label: 'Top 20 heap types' },
];

// The export theme is remembered for this session only; a new session starts at Light.
let sessionExportTheme: ThemeName = 'light';

/**
 * How do I hand this off? The exact export previewed as the working surface, with what to
 * include, pins and notes, and the exports in the shared right-hand column.
 */
export function Report() {
  const diagnosis = useApp((s) => s.diagnosis);
  const pins = usePins();
  const [sections, setSections] = useState<ReportSections>(defaultSections);
  const [status, setStatus] = useState<string | null>(null);
  const [exportTheme, setExportThemeState] = useState<ThemeName>(sessionExportTheme);
  const setExportTheme = (t: ThemeName) => {
    sessionExportTheme = t;
    setExportThemeState(t);
  };
  const threads = useRpc('threads.groups', { groupBy: 'stack', state: 'all', search: null }, sections.threads);
  const heap = useRpc(
    'heap.types',
    { groupBy: 'type', filter: null, offset: 0, limit: 20, sort: 'size' },
    sections.heap,
  );
  const info = useRpc('app.info', {});
  const { arg } = useRoute();

  const report = useMemo(
    () =>
      diagnosis
        ? buildReport(
            {
              diagnosis,
              pins: pins.pins,
              threadGroups: threads.data?.groups,
              heapTypes: heap.data?.items,
              generatedAt: new Date(),
              appVersion: info.data?.version,
              exportTheme,
            },
            sections,
          )
        : null,
    [diagnosis, pins.pins, threads.data, heap.data, sections, info.data, exportTheme],
  );

  // Palette commands open the report with an action to run: #/report/export-html and so on.
  useEffect(() => {
    if (!report || !arg) return;
    navigate('report');
    if (arg === 'export-markdown') void save('markdown');
    else if (arg === 'export-html') void save('html');
    else if (arg === 'copy-markdown') copyMarkdown();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [arg, !!report]);

  if (!diagnosis || !report) {
    return (
      <div className="view on" style={{ placeItems: 'center' }}>
        <p style={{ color: 'var(--gauge-fg-3)' }}>The report is available once analysis has produced a diagnosis.</p>
      </div>
    );
  }

  function copyMarkdown() {
    if (!report) return;
    navigator.clipboard.writeText(report.markdown).then(
      () => setStatus('Markdown copied to the clipboard'),
      (e) => setStatus(`Couldn't copy: ${messageOf(e)}`),
    );
  }

  async function save(format: 'markdown' | 'html') {
    if (!report) return;
    setStatus(null);
    try {
      const saved = await rpc.call('report.save', {
        format,
        fileName: report.fileName,
        content: format === 'html' ? report.html : report.markdown,
      });
      if (saved.path) setStatus(`Saved ${saved.path}`);
    } catch (e) {
      setStatus(`Couldn't save: ${messageOf(e)}`);
    }
  }

  return (
    <div className="view on report">
      <h2 className="g-sr-only">Incident report</h2>
      <div className="report-preview">
        <iframe title="Report preview" srcDoc={report.html} sandbox="" />
      </div>
      <SidePanel label="Report options">
        <div className="side">
          <div className="blk">
            <div className="lbl">Include</div>
            {toggles.map((t) => (
              <label key={t.key} className="check">
                <input
                  type="checkbox"
                  checked={sections[t.key]}
                  onChange={(e) => setSections({ ...sections, [t.key]: e.target.checked })}
                />{' '}
                {t.label}
              </label>
            ))}
          </div>
          <div className="blk">
            <div className="lbl">Pins &amp; notes</div>
            {pins.pins.length === 0 && (
              <p className="hint" style={{ margin: '6px 0 0' }}>
                Nothing pinned yet. Pin threads, locks, objects or findings (right-click a chip, or press{' '}
                <span className="g-kbd">P</span> in the inspector) and add a note: they show up here and in the report.
              </p>
            )}
            {pins.pins.map((p) => {
              const entity = refFor(p.uri, [{ uri: p.uri, kind: p.kind, label: p.label, detail: null }]);
              return (
                <div className="pin col" key={p.uri}>
                  <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                    <Chip entity={entity} />
                    <button
                      className="g-btn g-btn--ghost"
                      style={{ marginLeft: 'auto', padding: '1px 6px' }}
                      onClick={() => pins.unpin(p.uri)}
                      aria-label={`Unpin ${p.label}`}
                    >
                      ✕
                    </button>
                  </div>
                  <textarea
                    className="g-field note-field"
                    defaultValue={p.note}
                    placeholder="Add a note…"
                    onBlur={(e) => e.target.value !== p.note && pins.setNote(entity, e.target.value)}
                    aria-label={`Note for ${p.label}`}
                  />
                </div>
              );
            })}
          </div>
          <div className="blk">
            <div className="lbl" id="export-theme-label">
              Export theme
            </div>
            <div className="g-seg export-theme" role="group" aria-labelledby="export-theme-label">
              {(['light', 'dark'] as const).map((t) => (
                <button key={t} aria-pressed={exportTheme === t} onClick={() => setExportTheme(t)}>
                  {t === 'light' ? 'Light' : 'Dark'}
                </button>
              ))}
            </div>
          </div>
          <div className="blk" style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <button className="g-btn g-btn--primary" onClick={() => save('markdown')}>
              Export Markdown
            </button>
            <button className="g-btn" onClick={() => save('html')}>
              Export HTML
            </button>
            <button className="g-btn g-btn--ghost" onClick={copyMarkdown}>
              Copy Markdown
            </button>
            {status && (
              <p className="hint" style={{ margin: '4px 0 0', wordBreak: 'break-all' }} role="status">
                {status}
              </p>
            )}
          </div>
        </div>
      </SidePanel>
    </div>
  );
}

const messageOf = (e: unknown) => (e instanceof Error ? e.message : String(e));
