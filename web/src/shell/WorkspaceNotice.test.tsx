import { renderToStaticMarkup } from 'react-dom/server';
import { expect, it, vi } from 'vitest';
import type { useApp } from '../state/store';
import { WorkspaceNotice } from './WorkspaceNotice';

type State = ReturnType<typeof useApp.getState>;
let state: Partial<State> = {};
vi.mock('../state/store', () => ({ useApp: (selector: (s: Partial<State>) => unknown) => selector(state) }));

it('announces where pins are saved, from a status region that is there before the notice', () => {
  state = { dump: null };
  expect(renderToStaticMarkup(<WorkspaceNotice />)).toBe('<div role="status"></div>');

  state = { dump: { workspaceNotice: 'Couldn’t save to D:/dumps.' } as State['dump'] };
  const html = renderToStaticMarkup(<WorkspaceNotice />);
  expect(html).toMatch(/^<div role="status">.*Couldn’t save to D:\/dumps\..*Dismiss/);
});
