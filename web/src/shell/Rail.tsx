import { icons } from '../components/Icons';
import { dumpFreeViews, navigate, useRoute, viewChords, viewLabels, type View } from '../router';
import { useApp } from '../state/store';

const top: View[] = ['home', 'diagnosis', 'threads', 'locks', 'memory', 'objects', 'compare'];

/**
 * The left rail (Gauge g-nav, Std §3): the views, Report pinned near the foot, and the Settings
 * gear at the very foot. Views that need an open dump are disabled until one is.
 */
export function Rail() {
  const { view } = useRoute();
  const dump = useApp((s) => s.dump);
  const critical = useApp((s) => s.diagnosis?.findings.filter((f) => f.severity === 'critical').length ?? 0);
  const threads = useApp((s) => s.diagnosis?.dump.threadCount);
  const active = view === 'analyzing' ? 'home' : view === 'about' ? 'settings' : view;

  const button = (v: View, title?: string) => {
    const label = viewLabels[v];
    const chord = viewChords[v];
    return (
      <button
        key={v}
        title={title ?? `${label}  (G ${chord})`}
        aria-current={active === v ? 'page' : undefined}
        disabled={!dumpFreeViews.includes(v) && !dump}
        onClick={() => navigate(v)}
      >
        {icons[v as keyof typeof icons]}
        {label}
        {v === 'diagnosis' && critical > 0 && (
          <span className="g-count g-count--crit" aria-label={`${critical} critical`}>
            {critical}
          </span>
        )}
        {v === 'threads' && dump && threads != null && <span className="g-count">{threads}</span>}
      </button>
    );
  };

  return (
    <nav className="g-nav rail" aria-label="Views" data-region="rail" tabIndex={-1}>
      {top.map((v) => button(v))}
      <div className="sp" />
      {button('report')}
      <hr />
      {button('settings', 'Settings  (Ctrl+,)')}
    </nav>
  );
}
