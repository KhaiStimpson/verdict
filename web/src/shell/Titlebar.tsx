import { useEffect, useRef } from 'react';
import { icons } from '../components/Icons';
import { bytes, fileName, primaryRuntime } from '../format';
import { rpc } from '../rpc/client';
import { useRoute } from '../router';
import { useApp } from '../state/store';

/**
 * The window titlebar, drawn by the page (the host extends content into the titlebar and
 * paints only the caption buttons, top-right). The strip is draggable; the rects of anything
 * interactive in it are reported to the host as passthrough regions.
 */
export function Titlebar() {
  const dump = useApp((s) => s.dump);
  const diagnosis = useApp((s) => s.diagnosis);
  const setPalette = useApp((s) => s.setPalette);
  const { view } = useRoute();
  const ref = useRef<HTMLElement>(null);

  useEffect(() => {
    const report = () => {
      const rects = [...(ref.current?.querySelectorAll<HTMLElement>('[data-interactive]') ?? [])].map((el) => {
        const r = el.getBoundingClientRect();
        return { x: r.left, y: r.top, width: r.width, height: r.height };
      });
      void rpc.call('window.setTitlebar', { passthrough: rects }).catch(() => {});
    };
    report();
    const ro = new ResizeObserver(report);
    if (ref.current) ro.observe(ref.current);
    window.addEventListener('resize', report);
    return () => {
      ro.disconnect();
      window.removeEventListener('resize', report);
    };
  }, [dump]);

  const md = dump?.metadata;
  // The open dump's name and facts, or what Compare is comparing; nothing on Home.
  const doc =
    view === 'compare' ? 'Compare · 2 dumps' : dump && view !== 'home' ? fileName(dump.metadata.dumpPath) : null;

  return (
    <header className="titlebar" ref={ref}>
      <div className="tb-left">
        <img
          className="tb-icon"
          src="brand/verdict-small-16.png"
          srcSet="brand/verdict-small-16.png 1x, brand/verdict-small-32.png 2x"
          width={16}
          height={16}
          alt=""
        />
        <span className="tb-product">Verdict</span>
        {doc && <span className="dump">{doc}</span>}
        {md && doc && view !== 'compare' && (
          <span className="meta">
            {[diagnosis?.dump.runtime ?? primaryRuntime(md)?.productVersion, md.architecture, bytes(md.fileSizeBytes)]
              .filter(Boolean)
              .join(' · ')}
          </span>
        )}
      </div>
      <button
        className="g-btn g-btn--ghost search"
        data-interactive
        onClick={() => setPalette(true)}
        aria-keyshortcuts="Control+K"
      >
        {icons.search}
        Search…
        <span className="search-keys">
          <kbd className="g-kbd">Ctrl</kbd> <kbd className="g-kbd">K</kbd>
        </span>
      </button>
      <div className="tb-right">
        {/* Room for the system caption buttons (3 × 46px), which Windows draws over the page. */}
        <span className="wc" />
      </div>
    </header>
  );
}
