// Execute graphData.ts filter/reachability transforms directly under node:test without Vite/DOM.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import test from 'node:test';

const require = createRequire(import.meta.url);
const ts = require('typescript');
const source = await readFile(new URL('../src/explore/graph/graphData.ts', import.meta.url), 'utf8');
const compiled = ts.transpileModule(source, {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 },
}).outputText;
const { applyGraphFilters } = await import(`data:text/javascript;base64,${Buffer.from(compiled).toString('base64')}`);

function sampleGraph() {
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

test('prunes disconnected clusters via BFS reachability when constituent edges are hidden', () => {
  const res = applyGraphFilters(sampleGraph(), 'root', {
    hiddenRelations: new Set(['constituent']),
    orphanMode: 'hide',
  });
  const ids = res.data.nodes.map((n) => n.id);
  assert.deepEqual(ids, ['root', 'q395', 'math2', 'syn3']);
  assert.equal(res.orphanCount, 3);
  assert.equal(res.visibleNodes, 4);
  assert.equal(res.totalNodes, 7);
  assert.equal(res.visibleLinks, 3);
  assert.equal(res.totalLinks, 6);
});

test('ghosts disconnected clusters when orphanMode is ghost without inflating visible counts', () => {
  const res = applyGraphFilters(sampleGraph(), 'root', {
    hiddenRelations: new Set(['constituent']),
    orphanMode: 'ghost',
  });
  const ghostIds = res.data.nodes.filter((n) => n.ghost).map((n) => n.id).sort();
  assert.deepEqual(ghostIds, ['atomM', 'drift2', 'sent1']);
  assert.equal(res.visibleNodes, 4);
  assert.equal(res.orphanCount, 3);
});

test('clamps hop depth, hides selected tier buckets, and filters nodes without 4D belief', () => {
  const hop2 = applyGraphFilters(sampleGraph(), 'root', { maxHop: 2 });
  assert.ok(!hop2.data.nodes.map((n) => n.id).includes('syn3'));

  const noT0OrT4 = applyGraphFilters(sampleGraph(), 'root', { hiddenTiers: new Set(['0', '4+']) });
  assert.ok(!noT0OrT4.data.nodes.map((n) => n.id).includes('atomM'));
  assert.ok(!noT0OrT4.data.nodes.map((n) => n.id).includes('syn3'));

  const beliefOnly = applyGraphFilters(sampleGraph(), 'root', { requireBelief: true });
  assert.equal(beliefOnly.hasNullBelief, true);
  assert.deepEqual(beliefOnly.data.nodes.map((n) => n.id), ['root', 'q395', 'math2']);
});

test('supports regex search highlight and 1-hop ego focus', () => {
  const search = applyGraphFilters(sampleGraph(), 'root', { searchQuery: '/^math/i' });
  assert.equal(search.searchMatchCount, 2);
  assert.deepEqual(search.data.nodes.filter((n) => n.highlighted).map((n) => n.id), ['root', 'math2']);

  const ego = applyGraphFilters(sampleGraph(), 'root', { egoNodeId: 'q395' });
  assert.deepEqual(ego.data.nodes.map((n) => n.id).sort(), ['math2', 'q395', 'root']);
  assert.equal(ego.visibleLinks, 2);
});
