import type { WaitGraph, WaitGraphNode } from '../contracts.gen';
import { threadIdOf, uri } from '../entities';

/** What the inspector shows for a clicked node. A cluster, even of one thread, isn't an entity: its first thread is. */
export function inspectTarget(node: WaitGraphNode): string {
  return node.id.startsWith('cluster/') || node.count > 1 ? uri.thread(node.threadIds[0]) : node.id;
}

/** The node that stands for an entity: its own, or the cluster its thread is collapsed into. */
export function nodeFor(graph: Pick<WaitGraph, 'nodes'>, entityUri?: string): WaitGraphNode | undefined {
  if (!entityUri) return undefined;
  const thread = threadIdOf(entityUri);
  return (
    graph.nodes.find((n) => n.id === entityUri) ??
    (thread === undefined ? undefined : graph.nodes.find((n) => n.threadIds.includes(thread)))
  );
}
