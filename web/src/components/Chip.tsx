import type { MouseEvent, ReactNode } from 'react';
import type { EntityRef } from '../contracts.gen';
import { entityReadsAsProse } from '../entities';
import { useApp } from '../state/store';
import { useContextMenu } from './ContextMenu';
import { opensContextMenu } from './menuKeys';

interface ChipProps {
  entity: EntityRef;
  /** Extra text after the label, e.g. the request a thread is serving. */
  suffix?: ReactNode;
}

/**
 * The one link style for every entity (P2: "everything is an entity, every entity is a
 * link"). Click opens the inspector; right-click offers Pin, Copy and Show in graph.
 */
export function Chip({ entity, suffix }: ChipProps) {
  const inspect = useApp((s) => s.inspect);
  // The link whose entity the inspector shows is the current one.
  const current = useApp((s) => s.inspector.open && s.inspector.history[s.inspector.index] === entity.uri);
  const menu = useContextMenu();
  return (
    <button
      type="button"
      className={entityReadsAsProse[entity.kind] ? 'g-entity g-entity--sans' : 'g-entity'}
      title={entity.detail ?? entity.label}
      aria-current={current ? 'true' : undefined}
      onClick={(e: MouseEvent) => {
        e.stopPropagation();
        inspect(entity.uri);
      }}
      onContextMenu={(e) => menu.open(e, entity)}
      onKeyDown={(e) => {
        // Shift+F10 and the context-menu key open the same menu from the keyboard.
        if (opensContextMenu(e)) {
          e.preventDefault();
          menu.openFrom(e.currentTarget, entity);
        }
      }}
    >
      {entity.kind === 'thread' && entity.label.startsWith('#') ? `thread ${entity.label}` : entity.label}
      {suffix && <span className="sfx">{suffix}</span>}
    </button>
  );
}
