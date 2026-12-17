import { describe, expect, it } from 'vitest';
import { applyGraphFilters, type GraphData } from './graphData';

function sampleGraph(): GraphData {
  return {
    nodes: [
      { id: 'root', label: 'Mathematics', hop: 0, tier: 1, beliefX: 0, beliefY: 0, beliefZ: 0 },
      { id: 'atomM', label: 'M', hop: 1, tier: 0 },
      { id: 'sent1', label: 'A Catholic priest', hop: 1, tier: 2 },
      { id: 'drift2', label: 'professor', hop: 2, tier: 1, beliefX: 0.4, beliefY: 0.2, beliefZ: 0.1 },
      { id: 'q395', label: 'Q395', hop: 1, tier: 1, beliefX: 0.1, beliefY: -0.1, beliefZ: 0.2 },
      { id: 'math2', label: 'mathematics', hop: 2, tier: 1, beliefX: 0.2, beliefY: -0.2, beliefZ: 0.3 },
      { id: 'syn3', label: 'science of numbers', hop: 3, tier: 4 },
    ],
    links: [
      { source: 'root', target: 'atomM', kind: 'path', type: 'constituent', hop: 1, mu: 0, witnesses: 0, weight: 0, refuted: false, rating: 0, rd: 0, volatility: 0 },
      { source: 'sent1', target: 'root', kind: 'path', type: 'constituent', hop: 1, mu: 0, witnesses: 0, weight: 0, refuted: false, rating: 0, rd: 0, volatility: 0 },
      { source: 'sent1', target: 'drift2', kind: 'consensus', type: 'related', hop: 2, mu: 0.2, witnesses: 1, weight: 0.4, refuted: false, rating: 1550, rd: 100, volatility: 0.06 },
      { source: 'q395', target: 'root', kind: 'consensus', type: 'P3417', hop: 1, mu: 0.3, witnesses: 2, weight: 0.6, refuted: false, rating: 1620, rd: 80, volatility: 0.06 },
      { source: 'q395', target: 'math2', kind: 'consensus', type: 'label', hop: 2, mu: 0.35, witnesses: 2, weight: 0.7, refuted: false, rating: 1640, rd: 75, volatility: 0.06 },
      { source: 'math2', target: 'syn3', kind: 'consensus', type: 'definition', hop: 3, mu: 0.25, witnesses: 1, weight: 0.5, refuted: false, rating: 1580, rd: 90, volatility: 0.06 },
    ],
  };
}

describe('applyGraphFilters', () => {
  it('prunes disconnected clusters via BFS reachability when constituent edges are hidden', () => {
    const res = applyGraphFilters(sampleGraph(), 'root', {
      hiddenRelations: new Set(['constituent']),
      orphanMode: 'hide',
    });
    const ids = res.data.nodes.map((n) => n.id);
    expect(ids).toEqual(['root', 'q395', 'math2', 'syn3']);
    // sent1 and drift2 (only reachable via constituent -> sent1 -> drift2) plus atomM are pruned
    expect(res.orphanCount).toBe(3);
    expect(res.visibleNodes).toBe(4);
    expect(res.totalNodes).toBe(7);
    expect(res.visibleLinks).toBe(3);
    expect(res.totalLinks).toBe(6);
  });

  it('ghosts disconnected clusters when orphanMode is ghost without inflating visible counts', () => {
    const res = applyGraphFilters(sampleGraph(), 'root', {
      hiddenRelations: new Set(['constituent']),
      orphanMode: 'ghost',
    });
    const ghostIds = res.data.nodes.filter((n) => n.ghost).map((n) => n.id).sort();
    expect(ghostIds).toEqual(['atomM', 'drift2', 'sent1']);
    expect(res.visibleNodes).toBe(4);
    expect(res.orphanCount).toBe(3);
  });

  it('clamps hop depth, hides selected tier buckets, and filters nodes without 4D belief', () => {
    const hop2 = applyGraphFilters(sampleGraph(), 'root', { maxHop: 2 });
    expect(hop2.data.nodes.map((n) => n.id)).not.toContain('syn3');

    const noT0OrT4 = applyGraphFilters(sampleGraph(), 'root', { hiddenTiers: new Set(['0', '4+']) });
    expect(noT0OrT4.data.nodes.map((n) => n.id)).not.toContain('atomM');
    expect(noT0OrT4.data.nodes.map((n) => n.id)).not.toContain('syn3');

    const beliefOnly = applyGraphFilters(sampleGraph(), 'root', { requireBelief: true });
    expect(beliefOnly.hasNullBelief).toBe(true);
    expect(beliefOnly.data.nodes.map((n) => n.id)).toEqual(['root', 'q395', 'math2']);
  });

  it('supports regex search highlight and 1-hop ego focus', () => {
    const search = applyGraphFilters(sampleGraph(), 'root', { searchQuery: '/^math/i' });
    expect(search.searchMatchCount).toBe(2);
    expect(search.data.nodes.filter((n) => n.highlighted).map((n) => n.id)).toEqual(['root', 'math2']);

    const ego = applyGraphFilters(sampleGraph(), 'root', { egoNodeId: 'q395' });
    expect(ego.data.nodes.map((n) => n.id).sort()).toEqual(['math2', 'q395', 'root']);
    expect(ego.visibleLinks).toBe(2);
  });
});
