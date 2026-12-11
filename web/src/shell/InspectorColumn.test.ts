import { describe, expect, it } from 'vitest';
import { clampInspectorWidth } from './InspectorColumn';

describe('inspector width', () => {
  it('keeps the saved width when it fits', () => {
    expect(clampInspectorWidth(500, 1480)).toBe(500);
  });

  it('never goes below 300px', () => {
    expect(clampInspectorWidth(120, 1480)).toBe(300);
  });

  it('never takes more than half the window', () => {
    expect(clampInspectorWidth(900, 1480)).toBe(740);
    expect(clampInspectorWidth(900, 1201)).toBe(600);
  });
});
