import { useEffect, type KeyboardEvent, type RefObject } from 'react';

const items = (menu: HTMLElement | null) => [
  ...(menu?.querySelectorAll<HTMLElement>('[role^="menuitem"]:not([disabled])') ?? []),
];

/**
 * Keyboard for a Gauge menu (COMPONENTS.md "Menu"): focus goes to the first item when it opens;
 * Up and Down move and wrap; Home and End jump; Enter and Space activate (the item is a button);
 * Escape and Tab close it. Other keys are kept inside the menu and don't close it.
 */
export function useMenuKeys(ref: RefObject<HTMLElement | null>, open: boolean, close: () => void) {
  useEffect(() => {
    if (!open) return;
    const first = items(ref.current)[0];
    // After the reveal starts, so the item is focusable.
    const id = requestAnimationFrame(() => first?.focus());
    first?.focus();
    return () => cancelAnimationFrame(id);
  }, [open, ref]);

  return (e: KeyboardEvent) => {
    const list = items(ref.current);
    const at = list.indexOf(document.activeElement as HTMLElement);
    const move = (i: number) => list[(i + list.length) % list.length]?.focus();
    switch (e.key) {
      case 'ArrowDown':
        move(at + 1);
        break;
      case 'ArrowUp':
        move(at < 0 ? -1 : at - 1);
        break;
      case 'Home':
        move(0);
        break;
      case 'End':
        move(-1);
        break;
      case 'Escape':
      case 'Tab':
        close();
        break;
      case 'Enter':
      case ' ':
        // The focused item is a button: let the browser click it.
        e.stopPropagation();
        return;
      default:
        e.stopPropagation();
        return;
    }
    e.preventDefault();
    e.stopPropagation();
  };
}
