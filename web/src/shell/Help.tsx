import { useEffect, useRef } from 'react';
import { glossary } from '../glossary';
import { useApp } from '../state/store';

const keys: [string, string][] = [
  ['Ctrl K', 'Search requests, threads, locks, types, objects, commands'],
  ['Ctrl O', 'Open a dump'],
  ['Ctrl Shift D', 'Toggle live diagnostics'],
  ['Ctrl E', 'Export incident report'],
  [
    'G then H / D / T / L / M / O / C / R / S / A',
    'Go to Home, Diagnosis, Threads, Locks, Memory, Objects, Compare, Report, Settings, About',
  ],
  ['Ctrl ,', 'Open settings'],
  ['F6 / Shift F6', 'Move between the rail, the list and the inspector'],
  ['J / K', 'Next / previous row or finding'],
  ['Enter', 'Open or expand the selected row'],
  ['P', 'Pin or unpin what the inspector is showing'],
  ['Alt ← / Alt →', 'Inspector back / forward'],
  ['Esc', 'Close the palette, this overlay, or the inspector'],
  ['?', 'Show this list'],
];

/** The "?" overlay: every keyboard shortcut, and the glossary behind the dotted-underlined terms. */
export function Help() {
  const open = useApp((s) => s.helpOpen);
  const tab = useApp((s) => s.helpTab);
  const focus = useApp((s) => s.glossaryFocus);
  const setHelp = useApp((s) => s.setHelp);
  const focused = useRef<HTMLDivElement>(null);
  const dialog = useRef<HTMLDivElement>(null);
  const opener = useRef<HTMLElement | null>(null);

  useEffect(() => focused.current?.scrollIntoView({ block: 'center' }), [focus, tab]);

  // Focus moves into the dialog on open and back to what had it on close.
  useEffect(() => {
    if (open) {
      opener.current = document.activeElement as HTMLElement | null;
      // The first tab takes focus, so arrow keys and Tab work at once.
      dialog.current?.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')?.focus();
    } else if (opener.current) {
      opener.current.focus();
      opener.current = null;
    }
  }, [open]);

  return (
    <>
      <div className="g-scrim" hidden={!open} onClick={() => setHelp(false)} />
      <div
        ref={dialog}
        className="g-palette help-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="help-title"
        tabIndex={-1}
        hidden={!open}
      >
        <div className="g-pane-h">
          <h2 id="help-title" className="dialog-title">
            Help
          </h2>
          <div className="g-seg" role="tablist" aria-label="Help sections">
            <button role="tab" aria-selected={tab === 'keys'} onClick={() => useApp.setState({ helpTab: 'keys' })}>
              Keyboard shortcuts
            </button>
            <button
              role="tab"
              aria-selected={tab === 'glossary'}
              onClick={() => useApp.setState({ helpTab: 'glossary' })}
            >
              Glossary
            </button>
          </div>
          <div className="g-actions">
            <button className="g-btn g-btn--ghost" onClick={() => setHelp(false)} aria-label="Close help">
              ✕
            </button>
          </div>
        </div>
        {tab === 'keys' ? (
          <div role="tabpanel" aria-label="Keyboard shortcuts">
            <dl className="kv keys">
              {keys.map(([k, d]) => (
                <div key={k} className="contents">
                  <dt>
                    {k.split(' ').map((p, i) =>
                      ['then', '/', '←', '→'].includes(p) ? (
                        <span key={i} className="key-sep">
                          {p}
                        </span>
                      ) : (
                        <span key={i} className="g-kbd key">
                          {p}
                        </span>
                      ),
                    )}
                  </dt>
                  <dd>{d}</dd>
                </div>
              ))}
            </dl>
          </div>
        ) : (
          <div role="tabpanel" aria-label="Glossary">
            <dl className="glossary">
              {Object.entries(glossary)
                .sort(([a], [b]) => a.localeCompare(b))
                .map(([term, def]) => (
                  <div key={term} ref={term === focus ? focused : undefined} className={term === focus ? 'focus' : ''}>
                    <dt>{term}</dt>
                    <dd>{def}</dd>
                  </div>
                ))}
            </dl>
          </div>
        )}
      </div>
    </>
  );
}
