import { describe, expect, it } from 'vitest';
import { menuKeyAction, opensContextMenu } from './menuKeys';

describe('menu keyboard', () => {
  it('opens from Shift+F10 and the context-menu key', () => {
    expect(opensContextMenu({ key: 'F10', shiftKey: true })).toBe(true);
    expect(opensContextMenu({ key: 'ContextMenu', shiftKey: false })).toBe(true);
    expect(opensContextMenu({ key: 'F10', shiftKey: false })).toBe(false);
  });

  it('moves with the arrows and wraps at both ends', () => {
    expect(menuKeyAction('ArrowDown', 4, -1)).toBe(0);
    expect(menuKeyAction('ArrowDown', 4, 0)).toBe(1);
    expect(menuKeyAction('ArrowDown', 4, 3)).toBe(0);
    expect(menuKeyAction('ArrowUp', 4, 0)).toBe(3);
    expect(menuKeyAction('ArrowUp', 4, -1)).toBe(3);
  });

  it('jumps with Home and End, runs on Enter and Space, closes on Escape and Tab', () => {
    expect(menuKeyAction('Home', 4, 2)).toBe(0);
    expect(menuKeyAction('End', 4, 0)).toBe(3);
    expect(menuKeyAction('Enter', 4, 1)).toBe('activate');
    expect(menuKeyAction(' ', 4, 1)).toBe('activate');
    expect(menuKeyAction('Escape', 4, 1)).toBe('close');
    expect(menuKeyAction('Tab', 4, 1)).toBe('close');
  });

  it('keeps other keys inside the menu instead of closing it', () => {
    expect(menuKeyAction('p', 4, 1)).toBe('keep');
  });
});
