import type { EntityRef, Pin } from '../contracts.gen';
import { fileName, samePath } from '../format';
import { rpc } from '../rpc/client';
import { useApp } from './store';

/**
 * Runs a pins call and shows the new list, unless the dump it was for has gone in the meantime. A failure stays on
 * screen, with the note's text, until it is dismissed or the same pin is saved. Leaving the dump doesn't clear it:
 * a note is often saved by doing just that.
 */
export async function applyPins(pin: { uri: string; note?: string | null }, call: () => Promise<Pin[]>): Promise<void> {
  const openPath = () => useApp.getState().dump?.metadata.dumpPath;
  const path = openPath() ?? '';
  const { uri, note } = pin;
  try {
    const pins = await call();
    if (openPath() === path) useApp.getState().setPins(pins);
    const { pinError, dismissPinError } = useApp.getState();
    if (pinError?.uri === uri && samePath(pinError.path, path)) dismissPinError();
  } catch (e) {
    const reason = e instanceof Error ? e.message : String(e);
    const message = `Couldn't save the ${note ? 'note' : 'pin'} in ${fileName(path)}: ${reason}`;
    useApp.setState({ pinError: { path, uri, message, note: note || undefined } });
  }
}

/** Pins and notes, persisted by the host in the dump's workspace sidecar. */
export function usePins() {
  const pins = useApp((s) => s.pins);
  const upsert = (entity: EntityRef, note: string | null) =>
    applyPins({ uri: entity.uri, note }, () =>
      rpc.call('pins.upsert', { uri: entity.uri, kind: entity.kind, label: entity.label, note }),
    );
  return {
    pins,
    isPinned: (uri: string) => pins.some((p) => p.uri === uri),
    noteFor: (uri: string) => pins.find((p) => p.uri === uri)?.note ?? '',
    pin: (entity: EntityRef, note?: string) => upsert(entity, note ?? null),
    setNote: (entity: EntityRef, note: string) => upsert(entity, note),
    unpin: (uri: string) => applyPins({ uri }, () => rpc.call('pins.remove', { uri })),
  };
}
