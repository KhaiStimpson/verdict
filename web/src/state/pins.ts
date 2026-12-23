import type { EntityRef, Pin } from '../contracts.gen';
import { rpc } from '../rpc/client';
import { useApp } from './store';

/**
 * Runs a pins call and shows the new list, unless the dump it was for has gone in the meantime. A failure stays
 * on screen until the same pin is saved: saving another one doesn't bring back what was lost.
 */
export async function applyPins(uri: string, call: () => Promise<Pin[]>): Promise<void> {
  const openPath = () => useApp.getState().dump?.metadata.dumpPath;
  const path = openPath();
  try {
    const pins = await call();
    if (openPath() !== path) return;
    useApp.getState().setPins(pins);
    if (useApp.getState().pinError?.uri === uri) useApp.getState().dismissPinError();
  } catch (e) {
    if (openPath() === path)
      useApp.setState({
        pinError: { uri, message: `Couldn't save the pin: ${e instanceof Error ? e.message : String(e)}` },
      });
  }
}

/** Pins and notes, persisted by the host in the dump's workspace sidecar. */
export function usePins() {
  const pins = useApp((s) => s.pins);
  const upsert = (entity: EntityRef, note: string | null) =>
    applyPins(entity.uri, () =>
      rpc.call('pins.upsert', { uri: entity.uri, kind: entity.kind, label: entity.label, note }),
    );
  return {
    pins,
    isPinned: (uri: string) => pins.some((p) => p.uri === uri),
    noteFor: (uri: string) => pins.find((p) => p.uri === uri)?.note ?? '',
    pin: (entity: EntityRef, note?: string) => upsert(entity, note ?? null),
    setNote: (entity: EntityRef, note: string) => upsert(entity, note),
    unpin: (uri: string) => applyPins(uri, () => rpc.call('pins.remove', { uri })),
  };
}
