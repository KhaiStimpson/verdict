import { renderToStaticMarkup } from 'react-dom/server';
import { expect, it, vi } from 'vitest';
import type { useApp } from '../state/store';
import { PinNotice } from './PinNotice';

type State = ReturnType<typeof useApp.getState>;
let state: Partial<State> = {};
vi.mock('../state/store', () => ({ useApp: (selector: (s: Partial<State>) => unknown) => selector(state) }));

it('announces a pin that could not be saved, from an alert region that is there before it', () => {
  state = { pinError: null };
  expect(renderToStaticMarkup(<PinNotice />)).toBe('<div role="alert"></div>');

  state = { pinError: { path: 'a.dmp', uri: 'thread/1', message: 'Not saved: disk full' } };
  const html = renderToStaticMarkup(<PinNotice />);
  expect(html).toMatch(/^<div role="alert">.*Not saved: disk full.*Dismiss/);
  expect(html).not.toContain('Copy note');

  state = { pinError: { path: 'a.dmp', uri: 'thread/1', message: 'Not saved: disk full', note: 'Ask billing' } };
  expect(renderToStaticMarkup(<PinNotice />)).toContain('Copy note');
});
