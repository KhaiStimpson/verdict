import { useEffect, useMemo, useRef, useState } from 'react';
import type { Severity } from '../contracts.gen';
import { Sev } from '../components/Sev';
import { uri } from '../entities';
import { rpc } from '../rpc/client';
import { useDiagnostics } from '../debug/diagnostics';
import { dumpFreeViews, navigate, productName, viewChords, viewLabels, type View } from '../router';
import { useRpc } from '../state/queries';
import { useApp } from '../state/store';

interface Item {
  group: string;
  icon: string;
  iconColor?: string;
  label: string;
  meta?: string;
  sev?: { severity: Severity; label: string };
  keys?: string;
  run(): void;
}

/** Views the palette can go to, in rail order. Analyzing is a state, not a destination. */
const destinations: View[] = [
  'home',
  'diagnosis',
  'threads',
  'locks',
  'memory',
  'objects',
  'compare',
  'report',
  'settings',
  'about',
];

/**
 * Ctrl+K: jump to anything by name, address, type or route (Gauge g-palette, Std §4). It stays
 * mounted so the panel motion runs; the scrim covers the whole window, title bar included.
 * Closing returns focus to whatever had it, unless the command moved focus on purpose.
 */
export function Palette() {
  const open = useApp((s) => s.paletteOpen);
  const setOpen = useApp((s) => s.setPalette);
  const box = useRef<HTMLDivElement>(null);
  const opener = useRef<HTMLElement | null>(null);

  useEffect(() => {
    if (open) {
      opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
      return;
    }
    const active = document.activeElement;
    const lost = !active || active === document.body || !!box.current?.contains(active);
    if (lost) opener.current?.focus();
    opener.current = null;
  }, [open]);

  return (
    <>
      <div className="g-scrim" hidden={!open} onClick={() => setOpen(false)} />
      <div ref={box} className="g-palette" role="dialog" aria-modal="true" aria-label="Command palette" hidden={!open}>
        <PaletteBody open={open} close={() => setOpen(false)} />
      </div>
    </>
  );
}

function PaletteBody({ open, close }: { open: boolean; close(): void }) {
  const [q, setQ] = useState('');
  const [sel, setSel] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const dump = useApp((s) => s.dump);
  const diagnosis = useApp((s) => s.diagnosis);
  const inspect = useApp((s) => s.inspect);
  const openDump = useApp((s) => s.openDump);
  const closeDump = useApp((s) => s.closeDump);
  const threads = useRpc('threads.groups', { groupBy: 'flat', state: 'all', search: null }, !!dump);
  const graph = useRpc('locks.graph', { cyclesOnly: false }, !!dump);
  const types = useRpc(
    'heap.types',
    { groupBy: 'type', filter: null, offset: 0, limit: 400, sort: 'size' },
    !!dump && !!diagnosis?.complete,
  );

  // Each opening starts from an empty query with the first result active.
  useEffect(() => {
    if (!open) return;
    setQ('');
    setSel(0);
    input.current?.focus();
  }, [open]);

  const items = useMemo(() => {
    const all: Item[] = [];
    const go = (v: View, arg?: string) => () => navigate(v, arg);

    const requests = new Map<string, number>();
    threads.data?.groups.forEach((g) => g.request && requests.set(g.request, (requests.get(g.request) ?? 0) + 1));
    requests.forEach((n, route) =>
      all.push({
        group: 'Requests',
        icon: '⇢',
        iconColor: 'var(--gauge-info)',
        label: route,
        meta: `${n} thread${n === 1 ? '' : 's'}`,
        run: () => inspect(uri.request(route)),
      }),
    );

    threads.data?.groups.forEach((g) => {
      const id = g.threadIds[0];
      all.push({
        group: 'Threads',
        icon: '◆',
        label: `#${id} ${g.where}`,
        meta: g.request ?? undefined,
        sev:
          g.state === 'blocked' ? { severity: g.inDeadlock ? 'critical' : 'warning', label: g.stateLabel } : undefined,
        run: () => inspect(uri.thread(id)),
      });
    });

    graph.data?.locks.forEach((l) =>
      all.push({
        group: 'Locks',
        icon: '▲',
        label: l.name,
        meta: `0x${l.address.toString(16)} · ${l.waiters.length} waiting`,
        sev: l.inCycle ? { severity: 'critical', label: 'Cycle' } : undefined,
        run: () => inspect(l.uri),
      }),
    );

    types.data?.items.forEach((t) =>
      all.push({
        group: 'Types',
        icon: '▦',
        label: t.name,
        meta: `${t.count.toLocaleString('en-US')} instances`,
        run: () => navigate('memory', t.name),
      }),
    );

    const address = q.trim().match(/^(?:0x)?([0-9a-f]{6,16})$/i);
    if (dump && address) {
      all.push({
        group: 'Objects',
        icon: '●',
        label: `Go to object 0x${address[1]}`,
        run: () => navigate('objects', `0x${address[1]}`),
      });
    }

    diagnosis?.findings.forEach((f) =>
      all.push({
        group: 'Findings',
        icon: '!',
        label: f.title.replace(/`/g, ''),
        sev: { severity: f.severity, label: f.severity },
        run: () => inspect(uri.finding(f.id)),
      }),
    );

    const cmd = (label: string, run: () => void, keys?: string) =>
      all.push({ group: 'Commands', icon: '⌘', label, run, keys });
    cmd(
      'Open dump…',
      async () => {
        const picked = await rpc.call('dump.pick', {});
        if (picked.path) void openDump(picked.path);
      },
      'Ctrl O',
    );
    // Every view, with its G-chord. Dump-bound views are only offered with a dump open.
    for (const v of destinations) {
      if (!dump && !dumpFreeViews.includes(v)) continue;
      const chord = viewChords[v];
      cmd(`Go to ${viewLabels[v]}`, go(v), chord ? `G ${chord}` : undefined);
    }
    cmd('Open settings', go('settings'), 'Ctrl ,');
    cmd(`About ${productName}`, go('about'));
    if (dump) {
      cmd('Export incident report', go('report'), 'Ctrl E');
      cmd('Export Markdown', go('report', 'export-markdown'));
      cmd('Export HTML', go('report', 'export-html'));
      cmd('Copy report as Markdown', go('report', 'copy-markdown'));
      cmd('Re-run analysis', () => void useApp.getState().retryAnalysis(true));
      cmd('Close dump', () => void closeDump());
    }
    cmd('Compare two dumps', go('compare'));
    cmd('Keyboard shortcuts', () => useApp.getState().setHelp(true), '?');
    cmd('Toggle live diagnostics', () => useDiagnostics.getState().toggle(), 'Ctrl Shift D');
    return all;
  }, [threads.data, graph.data, types.data, q, diagnosis, dump, inspect, openDump, closeDump]);

  const filtered = useMemo(() => {
    const terms = q.toLowerCase().split(/\s+/).filter(Boolean);
    const scored = items
      .map((it) => {
        const hay = `${it.label} ${it.meta ?? ''}`.toLowerCase();
        if (!terms.every((t) => hay.includes(t.replace(/^#/, '#')))) return null;
        const score = terms.length ? terms.reduce((s, t) => s + hay.indexOf(t), 0) : 0;
        return { it, score };
      })
      .filter((x): x is { it: Item; score: number } => x !== null);
    const byGroup = new Map<string, Item[]>();
    for (const { it } of scored.sort((a, b) => a.score - b.score)) {
      const list = byGroup.get(it.group) ?? [];
      if (list.length < (q ? 6 : it.group === 'Commands' ? 8 : 4)) list.push(it);
      byGroup.set(it.group, list);
    }
    const order = ['Objects', 'Requests', 'Threads', 'Locks', 'Types', 'Findings', 'Commands'];
    return order.flatMap((g) => byGroup.get(g) ?? []);
  }, [items, q]);

  const choose = (it: Item | undefined) => {
    if (!it) return;
    close();
    it.run();
  };

  useEffect(() => {
    list.current?.querySelector(`#palette-opt-${sel}`)?.scrollIntoView({ block: 'nearest' });
  }, [sel]);

  const n = filtered.length;
  let lastGroup = '';
  return (
    <>
      <input
        ref={input}
        value={q}
        spellCheck={false}
        placeholder="Search requests, threads, locks, types, commands…"
        aria-label="Search"
        role="combobox"
        aria-expanded="true"
        aria-controls="palette-list"
        aria-autocomplete="list"
        aria-activedescendant={n ? `palette-opt-${sel}` : undefined}
        onChange={(e) => {
          setQ(e.target.value);
          setSel(0);
        }}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown') {
            e.preventDefault();
            if (n) setSel((s) => (s + 1) % n);
          } else if (e.key === 'ArrowUp') {
            e.preventDefault();
            if (n) setSel((s) => (s - 1 + n) % n);
          } else if (e.key === 'Enter') {
            choose(filtered[sel]);
          } else if (e.key === 'Escape') {
            e.stopPropagation();
            close();
          }
        }}
      />
      <div ref={list} id="palette-list" role="listbox" aria-label="Results">
        {n === 0 && <div className="g-group">No matches</div>}
        {filtered.map((it, i) => {
          const header =
            it.group !== lastGroup ? (
              <div className="g-group" role="presentation">
                {it.group}
              </div>
            ) : null;
          lastGroup = it.group;
          return (
            <div key={`${it.group}-${i}`} role="presentation">
              {header}
              <div
                id={`palette-opt-${i}`}
                role="option"
                aria-selected={i === sel}
                onMouseEnter={() => setSel(i)}
                onClick={() => choose(it)}
              >
                <span className="pi-label">
                  <span className="pi-icon" style={{ color: it.iconColor }} aria-hidden="true">
                    {it.icon}
                  </span>
                  <span className={it.group === 'Commands' || it.group === 'Findings' ? '' : 'mono'}>
                    {it.label} {it.meta && <span className="g-note">· {it.meta}</span>}
                  </span>
                </span>
                {it.sev ? (
                  <Sev severity={it.sev.severity} label={it.sev.label} />
                ) : it.keys ? (
                  <span className="g-note">
                    {it.keys.split(' ').map((k, j) => (
                      <span key={j} className="g-kbd pi-key">
                        {k}
                      </span>
                    ))}
                  </span>
                ) : (
                  <span />
                )}
              </div>
            </div>
          );
        })}
      </div>
    </>
  );
}
