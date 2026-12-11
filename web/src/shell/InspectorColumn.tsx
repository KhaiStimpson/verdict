import {
  createContext,
  useContext,
  useEffect,
  useRef,
  useState,
  useSyncExternalStore,
  type KeyboardEvent,
  type PointerEvent,
  type ReactNode,
} from 'react';
import { createPortal } from 'react-dom';
import { create } from 'zustand';
import { Inspector } from '../inspector/Inspector';
import { DEFAULT_INSPECTOR_WIDTH, MIN_INSPECTOR_WIDTH, useSettings } from '../state/settings';
import { useApp } from '../state/store';

/** Below this window width the inspector stops docking and becomes an overlay sheet (Std §3). */
export const SHEET_BREAKPOINT = 1200;
const STEP = 16;

const subscribeResize = (cb: () => void) => {
  window.addEventListener('resize', cb);
  return () => window.removeEventListener('resize', cb);
};
const windowWidth = () => (typeof window === 'undefined' ? 1480 : window.innerWidth);

export function useWindowWidth(): number {
  return useSyncExternalStore(subscribeResize, windowWidth, windowWidth);
}

/** The column's width: the saved InspectorWidth, kept between 300px and half the window. */
export function clampInspectorWidth(width: number, window: number): number {
  return Math.round(Math.max(MIN_INSPECTOR_WIDTH, Math.min(width, Math.floor(window * 0.5))));
}

/** How many views currently put side content in the column (0 or 1 in practice). */
const useSideCount = create<{ count: number }>(() => ({ count: 0 }));
const SlotContext = createContext<HTMLElement | null>(null);

/**
 * A view's own right-hand content (Diagnosis's side panel, Memory's largest objects, Report's
 * options). It sits in the shared column while the inspector is closed; below 1200px it falls
 * below the view's main content instead.
 */
export function SidePanel({ children, label }: { children: ReactNode; label: string }) {
  const slot = useContext(SlotContext);
  const narrow = useWindowWidth() < SHEET_BREAKPOINT;

  useEffect(() => {
    if (narrow) return;
    useSideCount.setState((s) => ({ count: s.count + 1 }));
    return () => useSideCount.setState((s) => ({ count: s.count - 1 }));
  }, [narrow]);

  if (narrow)
    return (
      <section className="side-inline" aria-label={label}>
        {children}
      </section>
    );
  return slot
    ? createPortal(
        <section className="side-content" aria-label={label}>
          {children}
        </section>,
        slot,
      )
    : null;
}

/**
 * The one right-hand column for every view (Std §3, Inspector): the inspector when an entity is
 * open, otherwise the view's side content. Docked and resizable from 1200px up, with the width
 * saved as InspectorWidth; below that, an overlay sheet that only the inspector uses.
 */
export function InspectorColumn({ children }: { children: ReactNode }) {
  const open = useApp((s) => s.inspector.open);
  const sideCount = useSideCount((s) => s.count);
  const saved = useSettings((s) => s.inspectorWidth);
  const setSettings = useSettings((s) => s.set);
  const win = useWindowWidth();
  const narrow = win < SHEET_BREAKPOINT;
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const [dragging, setDragging] = useState<number | null>(null);
  const column = useRef<HTMLDivElement>(null);

  const width = narrow ? DEFAULT_INSPECTOR_WIDTH : clampInspectorWidth(dragging ?? saved, win);
  const max = Math.floor(win * 0.5);
  const shown = open || (!narrow && sideCount > 0);
  const save = (w: number) => void setSettings({ inspectorWidth: clampInspectorWidth(w, win) });

  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    setDragging(width);
  };
  const onPointerMove = (e: PointerEvent<HTMLDivElement>) => {
    if (dragging === null || !column.current) return;
    const right = column.current.getBoundingClientRect().right;
    setDragging(clampInspectorWidth(right - e.clientX, win));
  };
  const onPointerUp = () => {
    if (dragging === null) return;
    save(dragging);
    setDragging(null);
  };
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      e.preventDefault();
      save(width + (e.key === 'ArrowLeft' ? STEP : -STEP));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      save(DEFAULT_INSPECTOR_WIDTH);
    }
  };

  return (
    <SlotContext.Provider value={slot}>
      {children}
      <div
        ref={column}
        className={`insp-col g-panel ${narrow ? 'is-sheet' : ''} ${dragging !== null ? 'is-resizing' : ''}`}
        style={{ width }}
        hidden={!shown}
        data-region="inspector"
        tabIndex={-1}
      >
        {!narrow && (
          <div
            className="splitter"
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize the inspector"
            aria-valuenow={width}
            aria-valuemin={MIN_INSPECTOR_WIDTH}
            aria-valuemax={max}
            tabIndex={0}
            title="Drag to resize; double-click to reset"
            onPointerDown={onPointerDown}
            onPointerMove={onPointerMove}
            onPointerUp={onPointerUp}
            onPointerCancel={onPointerUp}
            onDoubleClick={() => save(DEFAULT_INSPECTOR_WIDTH)}
            onKeyDown={onKeyDown}
          />
        )}
        <Inspector />
        <div ref={setSlot} className="side-slot" hidden={open || narrow} />
      </div>
    </SlotContext.Provider>
  );
}
