import { useVirtualizer } from '@tanstack/react-virtual';
import { useEffect, useMemo, useRef, useState } from 'react';
import type { HeapGrouping, HeapSort, TreemapCell } from '../contracts.gen';
import { squarify } from '../components/treemap';
import { shortType } from '../entities';
import { bytes, count } from '../format';
import { navigate, useRoute } from '../router';
import { SidePanel } from '../shell/InspectorColumn';
import { isTyping } from '../shell/keys';
import { useApp } from '../state/store';
import { useRpc } from '../state/queries';

const groupings: { id: HeapGrouping; label: string }[] = [
  { id: 'type', label: 'By type' },
  { id: 'generation', label: 'By generation' },
  { id: 'namespace', label: 'By namespace' },
];

// Treemap ramp from the Gauge theme (--gauge-tm-1…--gauge-tm-9), largest cell most saturated.
const shades = Array.from({ length: 9 }, (_, i) => `var(--gauge-tm-${i + 1})`);
const ROW = 28;

/** What's eating memory? Treemap and type table from the worker's aggregates; never raw objects. */
export function Memory() {
  const { arg: selected } = useRoute();
  const [groupBy, setGroupBy] = useState<HeapGrouping>('type');
  const [sort, setSort] = useState<HeapSort>('size');
  const [filter, setFilter] = useState('');
  const summary = useRpc('heap.summary', {});
  const types = useRpc('heap.types', { groupBy, filter: filter.trim() || null, offset: 0, limit: 1000, sort });
  const parent = useRef<HTMLDivElement>(null);
  const rows = types.data?.items ?? [];
  const max = Math.max(1, ...rows.map((r) => (sort === 'count' ? r.count : r.size)));

  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => parent.current,
    estimateSize: () => ROW,
    overscan: 10,
  });
  const ov = summary.data?.overview;
  const select = (name: string) => groupBy === 'type' && navigate('memory', name === selected ? undefined : name);

  // J/K and Up/Down step through the type rows, as in Threads (Std §10).
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const s = useApp.getState();
      if (isTyping(e.target) || e.ctrlKey || e.altKey || e.metaKey || s.paletteOpen || s.helpOpen) return;
      if (groupBy !== 'type' || !rows.length) return;
      const k = e.key.toLowerCase();
      if (k !== 'j' && k !== 'k' && e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      e.preventDefault();
      const at = rows.findIndex((r) => r.name === selected);
      const down = k === 'j' || e.key === 'ArrowDown';
      const next = Math.min(rows.length - 1, Math.max(0, (at < 0 ? -1 : at) + (down ? 1 : -1)));
      navigate('memory', rows[next].name);
      virtualizer.scrollToIndex(next, { align: 'auto' });
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  });

  return (
    <div className="view on memory">
      <div className="mem-main">
        <div className="g-pane-h">
          <h2>Managed heap</h2>
          {ov && (
            <span className="g-facts">
              {bytes(ov.totalBytes)} · {count(ov.objectCount)} objects
            </span>
          )}
          {summary.data && summary.data.freeBytes > 0 && (
            <span className="g-facts" title="Free space between objects (fragmentation)">
              {bytes(summary.data.freeBytes)} free
            </span>
          )}
          <div className="g-actions">
            <label className="field-label" htmlFor="type-filter">
              Filter types
            </label>
            <input
              id="type-filter"
              className="g-field filter"
              placeholder="Type or namespace"
              value={filter}
              onChange={(e) => setFilter(e.target.value)}
            />
            <div className="g-seg" role="group" aria-label="Grouping">
              {groupings.map((g) => (
                <button key={g.id} aria-pressed={groupBy === g.id} onClick={() => setGroupBy(g.id)}>
                  {g.label}
                </button>
              ))}
            </div>
          </div>
        </div>
        {summary.data && <Treemap cells={summary.data.treemap} selected={selected} onSelect={select} />}
        <div className="bar-row lbl head">
          <button className="sort" onClick={() => setSort('name')} aria-pressed={sort === 'name'}>
            {groupBy === 'type' ? 'Type' : groupBy === 'namespace' ? 'Namespace' : 'Generation'}{' '}
            {sort === 'name' && '↓'}
          </button>
          <button className="sort r" onClick={() => setSort('count')} aria-pressed={sort === 'count'}>
            Count {sort === 'count' && '↓'}
          </button>
          <button className="sort r" onClick={() => setSort('size')} aria-pressed={sort === 'size'}>
            Size {sort === 'size' && '↓'}
          </button>
          <span>Share</span>
        </div>
        <div className="scroll" ref={parent} role="listbox" aria-label="Types" tabIndex={0}>
          <div style={{ height: virtualizer.getTotalSize(), position: 'relative' }}>
            {virtualizer.getVirtualItems().map((v) => {
              const r = rows[v.index];
              return (
                <div
                  key={r.name}
                  className={`bar-row ${r.name === selected ? 'sel' : ''} ${groupBy === 'type' ? 'clickable' : ''}`}
                  role="option"
                  aria-selected={r.name === selected}
                  style={{
                    position: 'absolute',
                    top: 0,
                    left: 0,
                    right: 0,
                    height: ROW,
                    transform: `translateY(${v.start}px)`,
                  }}
                  onClick={() => select(r.name)}
                  title={r.name}
                >
                  <span
                    className="ty"
                    style={r.isApp ? { color: 'var(--gauge-fg-0)' } : { color: 'var(--gauge-fg-1)' }}
                  >
                    {r.name}
                  </span>
                  <span className="r">{count(r.count)}</span>
                  <span className="r">{bytes(r.size)}</span>
                  <div className="hbar">
                    <i style={{ width: `${Math.max(0.5, ((sort === 'count' ? r.count : r.size) / max) * 100)}%` }} />
                  </div>
                </div>
              );
            })}
          </div>
          {types.data && types.data.total > rows.length && (
            <div className="empty-row">
              Showing the first {count(rows.length)} of {count(types.data.total)}. Filter to find the rest.
            </div>
          )}
          {types.error && <div className="empty-row">Couldn't read the heap: {types.error.message}</div>}
          {types.data && rows.length === 0 && <div className="empty-row">No types match.</div>}
        </div>
      </div>
      <SidePanel label={selected ? 'Instances' : 'Largest objects'}>
        {selected ? <Instances typeName={selected} /> : <LargestObjects />}
      </SidePanel>
    </div>
  );
}

function Treemap({
  cells,
  selected,
  onSelect,
}: {
  cells: TreemapCell[];
  selected?: string;
  onSelect(name: string): void;
}) {
  const W = 1000;
  const H = 260;
  const rects = useMemo(
    () =>
      squarify(
        cells.map((c) => c.size),
        { x: 0, y: 0, w: W, h: H },
      ),
    [cells],
  );
  return (
    <div className="treemap-box" role="group" aria-label="Heap treemap by type">
      {cells.map((c, i) => {
        const r = rects[i];
        if (r.w < 1 || r.h < 1) return null;
        return (
          <button
            key={c.name}
            className={`tm ${c.name === selected ? 'on' : ''}`}
            style={{
              left: `${(r.x / W) * 100}%`,
              top: `${(r.y / H) * 100}%`,
              width: `${(r.w / W) * 100}%`,
              height: `${(r.h / H) * 100}%`,
              background: c.isOther ? 'var(--gauge-tm-9)' : (shades[i] ?? shades[shades.length - 1]),
            }}
            onClick={() => !c.isOther && onSelect(c.name)}
            title={`${c.name} · ${c.label} · ${Math.round(c.share * 100)}%`}
            disabled={c.isOther}
          >
            <b>{c.isOther ? c.name : shortType(c.name)}</b>
            <span>
              {c.label}
              {c.share >= 0.1 ? ` · ${Math.round(c.share * 100)}%` : ''}
            </span>
          </button>
        );
      })}
    </div>
  );
}

function LargestObjects() {
  const { data, isLoading } = useRpc('heap.largeObjects', {});
  return (
    <div className="side">
      <div className="ih">
        <div className="lbl">Largest objects, identified</div>
        <p className="hint tight">Named by reading their own fields and their owner.</p>
      </div>
      {isLoading && <div className="ib hint">Indexing references…</div>}
      {data?.length === 0 && <div className="ib hint">No objects over 85 KB (nothing on the Large Object Heap).</div>}
      {data?.map((o) => (
        <div
          key={o.uri}
          className="lobj"
          role="button"
          tabIndex={0}
          onClick={() => navigate('objects', `0x${o.address.toString(16)}`)}
          onKeyDown={(e) => e.key === 'Enter' && navigate('objects', `0x${o.address.toString(16)}`)}
        >
          <div className="id">{o.identity}</div>
          <div className="sub">
            {shortType(o.typeName)} · {bytes(o.size)} · {o.generation}
            {o.pinned ? ' · pinned' : ''} · 0x{o.address.toString(16)}
            {o.detail ? ` · ${o.detail}` : ''}
          </div>
        </div>
      ))}
    </div>
  );
}

function Instances({ typeName }: { typeName: string }) {
  const { data, isLoading } = useRpc('heap.instances', { typeName, offset: 0, limit: 100 });
  return (
    <div className="side">
      <div className="ih">
        <button className="g-entity g-entity--sans" onClick={() => navigate('memory')}>
          ← Largest objects
        </button>
        <div className="lbl" style={{ marginTop: 8 }}>
          Instances, largest first
        </div>
        <div className="mono" style={{ color: 'var(--gauge-fg-0)', marginTop: 4, wordBreak: 'break-all' }}>
          {typeName}
        </div>
        {data && (
          <p className="hint" style={{ margin: '4px 0 0' }}>
            {count(data.total)} instance{data.total === 1 ? '' : 's'}
            {data.total > data.items.length ? ` · showing ${data.items.length}` : ''}
          </p>
        )}
      </div>
      {isLoading && <div className="ib hint">Indexing references…</div>}
      {data?.items.map((o) => (
        <div
          key={o.uri}
          className="lobj"
          role="button"
          tabIndex={0}
          onClick={() => navigate('objects', `0x${o.address.toString(16)}`)}
          onKeyDown={(e) => e.key === 'Enter' && navigate('objects', `0x${o.address.toString(16)}`)}
        >
          <div className="id">{o.identity}</div>
          <div className="sub">
            {bytes(o.size)} · {o.generation} · 0x{o.address.toString(16)}
          </div>
        </div>
      ))}
    </div>
  );
}
