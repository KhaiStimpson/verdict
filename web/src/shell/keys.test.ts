import { describe, expect, it } from 'vitest';
import { activatesOnEnter, keyIntent, type KeyLike } from './keys';

const key = (k: string, extra: Partial<KeyLike> = {}): KeyLike => ({
  key: k,
  ctrlKey: false,
  metaKey: false,
  altKey: false,
  shiftKey: false,
  target: { tagName: 'DIV' },
  ...extra,
});

describe('global keys', () => {
  it('Ctrl+, opens Settings', () => {
    expect(keyIntent(key(',', { ctrlKey: true }), 0, 1000, false)).toEqual({ type: 'settings' });
  });

  it('G then S goes to Settings and G then A to About, within 1200ms', () => {
    expect(keyIntent(key('g'), 0, 1000, false)).toEqual({ type: 'chord' });
    expect(keyIntent(key('s'), 1000, 1500, false)).toEqual({ type: 'go', view: 'settings' });
    expect(keyIntent(key('a'), 1000, 2199, false)).toEqual({ type: 'go', view: 'about' });
    expect(keyIntent(key('s'), 1000, 2200, false)).toBeNull();
  });

  it('a G typed in a field, select or combobox does not start a chord', () => {
    for (const tagName of ['INPUT', 'TEXTAREA', 'SELECT']) {
      expect(keyIntent(key('g', { target: { tagName } }), 0, 1000, true)).toBeNull();
      expect(keyIntent(key('t', { target: { tagName } }), 900, 1000, true)).toBeNull();
    }
    const inCombobox = { tagName: 'DIV', closest: (s: string) => (s.includes('combobox') ? {} : null) };
    expect(keyIntent(key('g', { target: inCombobox }), 0, 1000, true)).toBeNull();
  });

  it('F6 and Shift+F6 move between regions', () => {
    expect(keyIntent(key('F6'), 0, 0, true)).toEqual({ type: 'region', back: false });
    expect(keyIntent(key('F6', { shiftKey: true }), 0, 0, true)).toEqual({ type: 'region', back: true });
  });

  it('P pins only with a dump open', () => {
    expect(keyIntent(key('p'), 0, 5000, true)).toEqual({ type: 'pin' });
    expect(keyIntent(key('p'), 0, 5000, false)).toBeNull();
  });
});

describe('activatesOnEnter', () => {
  it('is true inside a button or link, which Enter already presses', () => {
    const inside = (tag: string) => ({ tagName: 'SPAN', closest: (s: string) => (s.includes(tag) ? {} : null) });
    expect(activatesOnEnter(inside('button'))).toBe(true);
    expect(activatesOnEnter(inside('a[href]'))).toBe(true);
    expect(activatesOnEnter({ tagName: 'DIV', closest: () => null })).toBe(false);
    expect(activatesOnEnter(null)).toBe(false);
  });
});
