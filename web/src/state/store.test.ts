import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Diagnosis, DumpOpened, Pin } from '../contracts.gen';

const answers: Record<string, () => unknown> = {};
const handlers: Record<string, (payload: unknown) => void> = {};
vi.mock('../rpc/client', () => ({
  RpcError: class extends Error {},
  rpc: {
    call: vi.fn(async (method: string) => answers[method]?.()),
    on: (method: string, handler: (payload: unknown) => void) => (handlers[method] = handler),
  },
}));
vi.mock('../router', () => ({ navigate: vi.fn() }));

const { useApp } = await import('./store');
const { applyPins } = await import('./pins');
const { navigate } = await import('../router');

const opened = (dumpPath: string) => ({ metadata: { dumpPath }, cachedAnalysis: true }) as unknown as DumpOpened;
const diagnosis = (path: string) => ({ dump: { path }, complete: false }) as unknown as Diagnosis;
const pin = (uri: string) => ({ uri, kind: 'thread', label: uri, note: '' }) as unknown as Pin;

beforeEach(() => {
  for (const k of Object.keys(answers)) delete answers[k];
  useApp.setState({ dump: null, diagnosis: null, pins: [], error: null, pinError: null });
});

describe('switching dumps', () => {
  it("drops the last dump's pins at once and loads the new one's", async () => {
    useApp.setState({ pins: [pin('thread/1')] });
    answers['dump.open'] = () => opened('C:\\b.dmp');
    answers['analysis.get'] = () => ({});
    answers['pins.list'] = () => [pin('thread/2')];

    const opening = useApp.getState().openDump('C:\\b.dmp');
    expect(useApp.getState().pins).toEqual([]);
    await opening;
    expect(useApp.getState().pins.map((p) => p.uri)).toEqual(['thread/2']);
  });

  it('ignores a late analysis update from the dump that was closed', () => {
    useApp.setState({ dump: opened('C:\\b.dmp') });
    handlers['analysis.updated'](diagnosis('C:\\a.dmp'));
    expect(useApp.getState().diagnosis).toBeNull();
    handlers['analysis.updated'](diagnosis('c:\\B.dmp'));
    expect(useApp.getState().diagnosis).not.toBeNull();
  });

  it('ignores an analysis update that arrives while the next dump is still opening', async () => {
    answers['dump.open'] = () => {
      handlers['analysis.updated'](diagnosis('C:\\a.dmp'));
      return opened('C:\\b.dmp');
    };
    answers['analysis.get'] = () => ({});
    answers['pins.list'] = () => [];
    await useApp.getState().openDump('C:\\b.dmp');
    expect(useApp.getState().diagnosis).toBeNull();
  });

  it('shows the diagnosis when the analysis finished before the dump was open', async () => {
    answers['dump.open'] = () => ({ ...opened('C:\\b.dmp'), cachedAnalysis: false });
    answers['analysis.get'] = () => ({ diagnosis: { ...diagnosis('C:\\b.dmp'), complete: true } });
    answers['pins.list'] = () => [];
    await useApp.getState().openDump('C:\\b.dmp');
    expect(vi.mocked(navigate).mock.lastCall).toEqual(['diagnosis']);
  });

  it('ignores a pin saved for a dump that has since been closed', async () => {
    useApp.setState({ dump: opened('C:\\a.dmp') });
    await applyPins({ uri: 'thread/1' }, async () => {
      useApp.setState({ dump: opened('C:\\b.dmp') });
      return [pin('thread/1')];
    });
    expect(useApp.getState().pins).toEqual([]);
  });
});

const failed = () => Promise.reject(new Error('disk full'));

it('says when a pin could not be saved', async () => {
  useApp.setState({ dump: opened('C:\\a.dmp') });
  await applyPins({ uri: 'thread/1' }, failed);
  expect(useApp.getState().pinError?.message).toBe("Couldn't save the pin in a.dmp: disk full");
  // `error` would make the Analyzing screen say that the analysis failed.
  expect(useApp.getState().error).toBeNull();
});

it('keeps a failed pin on screen until that pin is saved', async () => {
  useApp.setState({ dump: opened('C:\\a.dmp') });
  await applyPins({ uri: 'thread/1' }, failed);

  await applyPins({ uri: 'thread/2' }, async () => [pin('thread/2')]);
  expect(useApp.getState().pinError?.uri).toBe('thread/1');

  // The same thread number in another dump is another pin.
  useApp.setState({ dump: opened('C:\\b.dmp') });
  await applyPins({ uri: 'thread/1' }, async () => [pin('thread/1')]);
  expect(useApp.getState().pinError?.uri).toBe('thread/1');

  useApp.setState({ dump: opened('c:\\A.dmp') });
  await applyPins({ uri: 'thread/1' }, async () => [pin('thread/1'), pin('thread/2')]);
  expect(useApp.getState().pinError).toBeNull();
});

describe('a note that fails to save as its dump goes away', () => {
  const note = { uri: 'thread/1', note: 'Ask the billing team' };
  const lost = { note: note.note, message: "Couldn't save the note in a.dmp: disk full" };

  it.each([
    ['closing it', () => useApp.getState().closeDump()],
    ['opening another', () => useApp.getState().openDump('C:\\b.dmp')],
  ])('is still reported, with its text, after %s', async (_, leave) => {
    answers['dump.open'] = () => opened('C:\\b.dmp');
    answers['analysis.get'] = () => ({});
    answers['pins.list'] = () => [];

    useApp.setState({ dump: opened('C:\\a.dmp') });
    await applyPins(note, failed);
    await leave();
    expect(useApp.getState().pinError).toMatchObject(lost);

    // The same, when the answer only comes once the dump is gone.
    useApp.setState({ dump: opened('C:\\a.dmp'), pinError: null });
    let fail = (_: Error) => {};
    const saving = applyPins(note, () => new Promise((_, reject) => (fail = reject)));
    await leave();
    fail(new Error('disk full'));
    await saving;
    expect(useApp.getState().pinError).toMatchObject(lost);
  });
});
