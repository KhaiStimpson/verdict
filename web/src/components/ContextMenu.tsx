import { createContext, useContext, useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import type { EntityRef } from '../contracts.gen';
import { navigate } from '../router';
import { usePins } from '../state/pins';
import { useApp } from '../state/store';
import { useMenuKeys } from './menuKeys';

interface MenuState {
  x: number;
  y: number;
  entity: EntityRef;
  /** The element that opened the menu; focus returns to it when the menu closes. */
  invoker: HTMLElement | null;
}

interface MenuApi {
  open(e: MouseEvent, entity: EntityRef): void;
  /** Opens the menu from the keyboard (Shift+F10 or the context-menu key), anchored to el. */
  openFrom(el: HTMLElement, entity: EntityRef): void;
}

const Ctx = createContext<MenuApi>({ open: () => {}, openFrom: () => {} });

export const useContextMenu = () => useContext(Ctx);

/**
 * Right-click, Shift+F10 or the context-menu key on any entity link: Open, Pin, Copy, Show in
 * graph. A Gauge menu: arrows move and wrap, Home and End jump, Enter and Space run, Escape and
 * Tab close and return focus to the link.
 */
export function ContextMenuProvider({ children }: { children: ReactNode }) {
  const [menu, setMenu] = useState<MenuState | null>(null);
  const inspect = useApp((s) => s.inspect);
  const pins = usePins();
  const ref = useRef<HTMLDivElement>(null);

  const close = (restoreFocus: boolean) => {
    const invoker = menu?.invoker;
    setMenu(null);
    if (restoreFocus) invoker?.focus();
  };
  const onKeyDown = useMenuKeys(ref, menu !== null, () => close(true));

  useEffect(() => {
    if (!menu) return;
    const onPointer = (e: PointerEvent) => {
      if (!ref.current?.contains(e.target as Node)) setMenu(null);
    };
    const onBlur = () => setMenu(null);
    window.addEventListener('pointerdown', onPointer);
    window.addEventListener('blur', onBlur);
    return () => {
      window.removeEventListener('pointerdown', onPointer);
      window.removeEventListener('blur', onBlur);
    };
  }, [menu]);

  const api: MenuApi = {
    open(e, entity) {
      e.preventDefault();
      e.stopPropagation();
      const invoker = e.currentTarget as HTMLElement;
      // A contextmenu event from the keyboard has no pointer position: anchor to the element.
      if (e.clientX === 0 && e.clientY === 0) api.openFrom(invoker, entity);
      else setMenu({ x: e.clientX, y: e.clientY, entity, invoker });
    },
    openFrom(el, entity) {
      const r = el.getBoundingClientRect();
      setMenu({ x: r.left, y: r.bottom + 2, entity, invoker: el });
    },
  };

  const run = (action: () => unknown) => {
    void action();
    close(true);
  };
  const pinned = menu ? pins.isPinned(menu.entity.uri) : false;
  return (
    <Ctx.Provider value={api}>
      {children}
      <div
        ref={ref}
        className="g-menu menu-float"
        style={menu ? { left: menu.x, top: menu.y } : undefined}
        role="menu"
        aria-label={menu ? `Actions for ${menu.entity.label}` : 'Entity actions'}
        hidden={!menu}
        onKeyDown={onKeyDown}
      >
        {menu && (
          <>
            <button role="menuitem" tabIndex={-1} onClick={() => run(() => inspect(menu.entity.uri))}>
              Open in inspector
            </button>
            <button
              role="menuitem"
              tabIndex={-1}
              onClick={() => run(() => (pinned ? pins.unpin(menu.entity.uri) : pins.pin(menu.entity)))}
            >
              {pinned ? 'Unpin' : 'Pin'} <span className="g-kbd">P</span>
            </button>
            <button
              role="menuitem"
              tabIndex={-1}
              onClick={() => run(() => navigator.clipboard?.writeText(menu.entity.label))}
            >
              Copy name
            </button>
            {(menu.entity.kind === 'thread' || menu.entity.kind === 'lock') && (
              <button role="menuitem" tabIndex={-1} onClick={() => run(() => navigate('locks', menu.entity.uri))}>
                Show in graph
              </button>
            )}
          </>
        )}
      </div>
    </Ctx.Provider>
  );
}
