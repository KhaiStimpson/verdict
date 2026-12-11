import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DelayedLoading } from './Loading';

describe('loading delay and minimum', () => {
  let shown: boolean[];
  let loader: DelayedLoading;

  beforeEach(() => {
    vi.useFakeTimers();
    shown = [];
    loader = new DelayedLoading(
      (v) => shown.push(v),
      300,
      400,
      () => Date.now(),
    );
  });
  afterEach(() => {
    loader.dispose();
    vi.useRealTimers();
  });

  it('stays hidden for a wait shorter than 300ms', () => {
    loader.set(true);
    vi.advanceTimersByTime(299);
    loader.set(false);
    vi.advanceTimersByTime(1000);
    expect(shown).toEqual([]);
  });

  it('appears at 300ms', () => {
    loader.set(true);
    vi.advanceTimersByTime(299);
    expect(shown).toEqual([]);
    vi.advanceTimersByTime(1);
    expect(shown).toEqual([true]);
  });

  it('stays visible for at least 400ms once shown', () => {
    loader.set(true);
    vi.advanceTimersByTime(300);
    vi.advanceTimersByTime(50);
    loader.set(false);
    vi.advanceTimersByTime(349);
    expect(shown).toEqual([true]);
    vi.advanceTimersByTime(1);
    expect(shown).toEqual([true, false]);
  });

  it('hides at once when it has already been up for 400ms', () => {
    loader.set(true);
    vi.advanceTimersByTime(300 + 500);
    loader.set(false);
    expect(shown).toEqual([true, false]);
  });
});
