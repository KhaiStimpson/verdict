import { useEffect, type KeyboardEvent, type RefObject } from 'react';

const items = (menu: HTMLElement | null) => [
  ...(menu?.querySelectorAll<HTMLElement>('[role^="menuitem"]:not([disabled])') ?? []),
];

/** Shift+F10 and the context-menu key open an element's menu from the keyboard. */
export const opensContextMenu = (e: { key: string; shiftKey: boolean }) =>
  (e.shiftKey && e.key === 'F10') || e.key === 'ContextMenu';

/**
 * What a key does in a Gauge menu of count items with item at focused (-1 for none): the index to
 * focus next, 'close', 'activate' (the browser clicks the focused button), or 'keep' (swallowed,
 * so typing doesn't close the menu). Up and Down wrap; Home and End jump.
 */
export function menuKeyAction(key: string, count: number, at: number): number | 'close' | 'activate' | 'keep' {
  const wrap = (i: number) => (i + count) % count;
  switch (key) {
    case 'ArrowDown':
      return wrap(at + 1);
    case 'ArrowUp':
      return wrap(at < 0 ? -1 : at - 1);
    case 'Home':
      return 0;
    case 'End':
      return count - 1;
    case 'Escape':
    case 'Tab':
      return 'close';
    case 'Enter':
    case ' ':
      return 'activate';
    default:
      return 'keep';
  }
}

/**
 * Keyboard for a Gauge menu (COMPONENTS.md "Menu"): focus goes to the first item when it opens,
 * then menuKeyAction decides. Other keys are kept inside the menu and don't close it.
 */
export function useMenuKeys(ref: RefObject<HTMLElement | null>, open: boolean, close: () => void) {
  useEffect(() => {
    if (open) items(ref.current)[0]?.focus();
  }, [open, ref]);

  return (e: KeyboardEvent) => {
    const list = items(ref.current);
    const action = menuKeyAction(e.key, list.length, list.indexOf(document.activeElement as HTMLElement));
    e.stopPropagation();
    if (action === 'activate' || action === 'keep') return;
    e.preventDefault();
    if (action === 'close') close();
    else list[action]?.focus();
  };
}
