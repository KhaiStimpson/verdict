import { describe, expect, it } from 'vitest';
import type { WaitGraphNode } from '../contracts.gen';
import { inspectTarget, nodeFor } from './waitGraph';

const node = (id: string, threadIds: number[], count = threadIds.length || 1) =>
  ({ id, kind: id.startsWith('lock/') ? 'lock' : 'thread', threadIds, count }) as unknown as WaitGraphNode;

const lock = node('lock/0x10', []);
const thread = node('thread/47', [47]);
const lone = node('cluster/lock/0x10', [9]);
const several = node('cluster/lock/0x20', [11, 12]);
const graph = { nodes: [lock, thread, lone, several] };

describe('inspectTarget', () => {
  it('opens the entity itself', () => {
    expect(inspectTarget(lock)).toBe('lock/0x10');
    expect(inspectTarget(thread)).toBe('thread/47');
  });

  it('opens the first thread of a cluster, even a cluster of one', () => {
    expect(inspectTarget(lone)).toBe('thread/9');
    expect(inspectTarget(several)).toBe('thread/11');
  });
});

describe('nodeFor', () => {
  it('finds the node, or the cluster a thread is collapsed into', () => {
    expect(nodeFor(graph, 'lock/0x10')).toBe(lock);
    expect(nodeFor(graph, 'thread/12')).toBe(several);
  });

  it('finds nothing for an entity outside the graph', () => {
    expect(nodeFor(graph, 'thread/99')).toBeUndefined();
    expect(nodeFor(graph, undefined)).toBeUndefined();
  });
});
