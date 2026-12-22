import { useEffect, useRef } from 'react';
import type { EntityRef } from '../contracts.gen';
import { usePins } from '../state/pins';

export function PinButtons({ entity }: { entity: EntityRef }) {
  const pins = usePins();
  const pinned = pins.isPinned(entity.uri);
  return (
    <span style={{ marginLeft: 'auto', display: 'flex', gap: 6 }}>
      <button
        className="g-btn"
        onClick={() => (pinned ? pins.unpin(entity.uri) : pins.pin(entity))}
        title={pinned ? 'Unpin (P)' : 'Pin (P)'}
        aria-pressed={pinned}
      >
        {pinned ? 'Pinned' : 'Pin'}
      </button>
      <button className="g-btn g-btn--ghost" onClick={() => navigator.clipboard?.writeText(entity.label)}>
        Copy name
      </button>
    </span>
  );
}

export function NoteEditor({ entity }: { entity: EntityRef }) {
  const pins = usePins();
  return pins.isPinned(entity.uri) ? <NoteField key={entity.uri} entity={entity} /> : null;
}

function NoteField({ entity }: { entity: EntityRef }) {
  const pins = usePins();
  const unsaved = useRef<(() => void) | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const save = () => {
    clearTimeout(timer.current);
    unsaved.current?.();
    unsaved.current = null;
  };
  // Leaving by keyboard (Alt+Left) removes the field without a blur event.
  useEffect(() => save, []);
  return (
    <div className="ib">
      <label className="lbl" htmlFor={`note-${entity.uri}`}>
        Note
      </label>
      <textarea
        id={`note-${entity.uri}`}
        className="g-field note-field"
        defaultValue={pins.noteFor(entity.uri)}
        placeholder="What you found, who to ask, what to check next…"
        onChange={(e) => {
          const note = e.target.value;
          unsaved.current = () => void pins.setNote(entity, note);
          // Opening the report (Ctrl+E) or closing the window leaves the field in place, so don't wait for blur.
          clearTimeout(timer.current);
          timer.current = setTimeout(save, 400);
        }}
        onBlur={save}
      />
    </div>
  );
}
