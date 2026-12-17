/** Consensus-graph data model and pure transforms: types, layout seeds, web/star conversion and relation filtering. */
import type { ExploreConsensusRow } from '../types';
import type { WalkPathNode } from '../store';

export interface WebNode {
  id: string;
  label: string;
  hop: number;
  tier?: number | null;
  walk?: boolean;
  ghost?: boolean;
  highlighted?: boolean;
  dimmed?: boolean;
  beliefX?: number;
  beliefY?: number;
  beliefZ?: number;
  x?: number;
  y?: number;
  z?: number;
  fx?: number;
  fy?: number;
  fz?: number;
}

export interface WebEdge {
  kind?: 'path' | 'attestation' | 'consensus';
  ordinal?: number | null;
  run?: number | null;
  matches?: number | null;
  source: string;
  target: string;
  type: string;
  mu: number;
  witnesses: number;
  hop: number;
  /** Canonical OP4 complete weight: signed Glicko expectation in [-1, 1]. */
  weight: number;
  /** Canonical optimistic-bound verdict from consensus.refuted(rating, rd). */
  refuted: boolean;
  rating: number;
  rd: number;
  volatility: number;
  walk?: boolean;
  ghost?: boolean;
  dimmed?: boolean;
}

export interface WebGraph {
  nodes: WebNode[];
  edges: WebEdge[];
}

export type Dim = 'belief' | '2d' | '3d';
export type GraphData = { nodes: WebNode[]; links: WebEdge[] };

/** World units — stay small vs link length so zoom-in is readable. */
export const NODE_REL_SIZE = 0.9;
export const SHELL_RADIUS = 78;
export const LINK_BASE = 52;
export const CHARGE = -420;
export const MIN_BELIEF_SEPARATION = 18;

export function clamp(n: number, lo: number, hi: number) {
  return Math.min(hi, Math.max(lo, n));
}

function hash32(text: string): number {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 0x01000193);
  }
  return h >>> 0;
}

function unitDirection(id: string): [number, number, number] {
  const u = (hash32(`${id}\0u`) + 0.5) / 0x100000000;
  const v = (hash32(`${id}\0v`) + 0.5) / 0x100000000;
  const z = 1 - 2 * u;
  const phi = 2 * Math.PI * v;
  const xy = Math.sqrt(Math.max(0, 1 - z * z));
  return [Math.cos(phi) * xy, Math.sin(phi) * xy, z];
}

/**
 * Deterministic point on a 3-D shell, hashed from the entity id with radius scaled by hop.
 * Regenerated whenever the 3-D renderer gets its own copy, so a 2-D simulation's z=0
 * coordinates never seed the 3-D force system into a planar symmetry.
 */
function volumetricSeed(id: string, hop: number): [number, number, number] {
  const [ux, uy, uz] = unitDirection(id);
  const radius = Math.max(1, hop) * SHELL_RADIUS;
  return [ux * radius, uy * radius, uz * radius];
}

/**
 * Enforce a deterministic minimum center-to-center separation in belief space so
 * spectrally twin or tightly clustered entities remain individually legible instead
 * of collapsing onto one point. Preserves spectral direction and center anchoring.
 */
function resolveBeliefOverlap(nodes: WebNode[], centerId: string, minDist: number): void {
  const n = nodes.length;
  if (n < 2) return;
  const ax = new Float64Array(n);
  const ay = new Float64Array(n);
  const az = new Float64Array(n);
  const px = new Float64Array(n);
  const py = new Float64Array(n);
  const pz = new Float64Array(n);
  const fixed = new Uint8Array(n);

  for (let i = 0; i < n; i++) {
    ax[i] = px[i] = nodes[i].x ?? 0;
    ay[i] = py[i] = nodes[i].y ?? 0;
    az[i] = pz[i] = nodes[i].z ?? 0;
    if (nodes[i].id === centerId) fixed[i] = 1;
  }

  const minSq = minDist * minDist;
  const iterations = n > 320 ? 16 : 28;
  for (let iter = 0; iter < iterations; iter++) {
    let moved = false;
    for (let i = 0; i < n; i++) {
      for (let j = i + 1; j < n; j++) {
        let dx = px[j] - px[i];
        let dy = py[j] - py[i];
        let dz = pz[j] - pz[i];
        let dSq = dx * dx + dy * dy + dz * dz;
        if (dSq >= minSq) continue;
        moved = true;
        let dist = Math.sqrt(dSq);
        if (dist < 1e-6) {
          const [ux, uy, uz] = unitDirection(`${nodes[i].id}\0${nodes[j].id}`);
          dx = ux; dy = uy; dz = uz; dist = 1;
        } else {
          dx /= dist; dy /= dist; dz /= dist;
        }
        const push = (minDist - dist) * 0.55;
        if (fixed[i] && !fixed[j]) {
          px[j] += dx * push * 2; py[j] += dy * push * 2; pz[j] += dz * push * 2;
        } else if (fixed[j] && !fixed[i]) {
          px[i] -= dx * push * 2; py[i] -= dy * push * 2; pz[i] -= dz * push * 2;
        } else if (!fixed[i] && !fixed[j]) {
          px[i] -= dx * push; py[i] -= dy * push; pz[i] -= dz * push;
          px[j] += dx * push; py[j] += dy * push; pz[j] += dz * push;
        }
      }
    }
    if (!moved) break;
    // Gently pull back toward spectral anchors during early passes only, then let final
    // passes finish strictly above minDist without re-colliding.
    if (iter < iterations - 6) {
      for (let i = 0; i < n; i++) {
        if (fixed[i]) continue;
        px[i] += (ax[i] - px[i]) * 0.06;
        py[i] += (ay[i] - py[i]) * 0.06;
        pz[i] += (az[i] - pz[i]) * 0.06;
      }
    }
  }

  for (let i = 0; i < n; i++) {
    nodes[i].x = px[i]; nodes[i].y = py[i]; nodes[i].z = pz[i];
    nodes[i].fx = px[i]; nodes[i].fy = py[i]; nodes[i].fz = pz[i];
  }
}

/**
 * A fresh node and link copy for one render dimension. react-force-graph mutates node
 * coordinates and link endpoints in place, so the 2-D and 3-D engines never share objects.
 */
export function graphForDimension(base: GraphData, dim: Dim, centerId: string): GraphData {
  const spectral = base.nodes.filter((n) =>
    Number.isFinite(n.beliefX) && Number.isFinite(n.beliefY) && Number.isFinite(n.beliefZ));
  const beliefReady = dim === 'belief' && spectral.length > 0;
  const center = spectral.find((n) => n.id === centerId) ?? spectral[0];
  const cx = center?.beliefX ?? 0, cy = center?.beliefY ?? 0, cz = center?.beliefZ ?? 0;
  let spectralScale = 1;
  const targetRadius = Math.max(
    SHELL_RADIUS * 1.8,
    Math.min(SHELL_RADIUS * 5.5, SHELL_RADIUS * Math.sqrt(Math.max(2, spectral.length)) * 0.62),
  );
  if (beliefReady) {
    const radii = spectral
      .map((n) => Math.hypot((n.beliefX ?? 0) - cx, (n.beliefY ?? 0) - cy, (n.beliefZ ?? 0) - cz))
      .filter((r) => r > 1e-9)
      .sort((a, b) => a - b);
    // Scale by the 85th-percentile spectral radius rather than a single far outlier
    // so the core cluster fills the viewport instead of collapsing into a pinpoint.
    const refRadius = radii.length > 0
      ? radii[Math.min(radii.length - 1, Math.floor(radii.length * 0.85))]
      : 0;
    spectralScale = refRadius > 0 ? targetRadius / refRadius : 1;
  }

  const softOuterLimit = targetRadius * 1.6;
  const nodes = base.nodes.map((node) => {
    const clean: WebNode = {
      id: node.id, label: node.label, hop: node.hop, tier: node.tier, walk: node.walk,
      ghost: node.ghost, highlighted: node.highlighted, dimmed: node.dimmed,
      beliefX: node.beliefX, beliefY: node.beliefY, beliefZ: node.beliefZ,
    };
    if (beliefReady) {
      if (Number.isFinite(node.beliefX) && Number.isFinite(node.beliefY) && Number.isFinite(node.beliefZ)) {
        let x = ((node.beliefX ?? 0) - cx) * spectralScale;
        let y = ((node.beliefY ?? 0) - cy) * spectralScale;
        let z = ((node.beliefZ ?? 0) - cz) * spectralScale;
        const r = Math.hypot(x, y, z);
        if (r > softOuterLimit) {
          const compressed = softOuterLimit + targetRadius * 0.45 * Math.log1p((r - softOuterLimit) / targetRadius);
          const s = compressed / r;
          x *= s; y *= s; z *= s;
        }
        return { ...clean, x, y, z, fx: x, fy: y, fz: z };
      }
      // A vertex with no positive conductance is outside the positive belief
      // manifold. Keep it visible, but scatter it deterministically beyond the
      // coherent spectral basin rather than pinning every dead end at (0,0,0).
      const [ux, uy, uz] = unitDirection(node.id);
      const outerRadius = targetRadius * (1.28 + Math.min(3, Math.max(0, node.hop)) * 0.16);
      const x = ux * outerRadius;
      const y = uy * outerRadius;
      const z = uz * outerRadius;
      return { ...clean, x, y, z, fx: x, fy: y, fz: z };
    }
    if (node.id === centerId) {
      return dim !== '2d'
        ? { ...clean, x: 0, y: 0, z: 0, fx: 0, fy: 0, fz: 0 }
        : { ...clean, x: 0, y: 0, fx: 0, fy: 0 };
    }
    if (dim !== '2d') {
      const [x, y, z] = volumetricSeed(node.id, node.hop);
      return { ...clean, x, y, z };
    }
    return clean;
  });
  if (beliefReady) {
    resolveBeliefOverlap(nodes, centerId, MIN_BELIEF_SEPARATION);
  }
  return { nodes, links: base.links.map((link) => ({ ...link })) };
}

/** Positive signed Glicko standing binds the layout; neutral/refuted strands do not. */
export function binding(weight: number): number {
  if (!Number.isFinite(weight)) return 0;
  return Math.min(1, Math.max(0, weight));
}

// Physics for connected topology is separate from the native belief weights.
export function spring(l: WebEdge): number {
  if (l.walk || l.kind === 'attestation') return 1;
  if (l.kind === 'path') return 0.6;
  return binding(l.weight);
}

/** Witness mass is visual evidence only; Glicko already folded it into standing. */
export function witnessMass(witnesses: number): number {
  if (!(witnesses > 0) || !Number.isFinite(witnesses)) return 0;
  return Math.min(1, Math.log2(witnesses + 1) / 6);
}

export function fromWeb(web: WebGraph, walkPath: WalkPathNode[]): GraphData {
  const unique = new Map<string, WebNode>();
  for (const n of web.nodes) {
    if (unique.has(n.id)) continue;
    unique.set(n.id, {
      id: n.id,
      label: n.label,
      hop: n.hop,
      tier: n.tier ?? null,
      beliefX: n.beliefX,
      beliefY: n.beliefY,
      beliefZ: n.beliefZ,
      walk: walkIdsHas(walkPath, n.id),
    });
  }
  const nodes = [...unique.values()];
  const seen = new Set(nodes.map((n) => n.id));
  for (const step of walkPath) {
    if (!seen.has(step.idHex)) {
      nodes.push({ id: step.idHex, label: step.label, hop: 0, walk: true });
      seen.add(step.idHex);
    }
  }
  const rawLinks: WebEdge[] = web.edges
    .filter((e) => e.source !== e.target)
    .map((e) => ({ ...e, walk: false }));
  // Collapse parallel repeated path placements between the same (source, target, type)
  // onto one canvas line with aggregated run count; consensus/attestation links stay 1:1
  // with their distinct claims and the inspection table retains every raw placement.
  const links: WebEdge[] = [];
  const collapsedPaths = new Map<string, WebEdge>();
  for (const edge of rawLinks) {
    if (edge.kind !== 'path') {
      links.push(edge);
      continue;
    }
    const key = `${edge.source}\0${edge.target}\0${edge.type}`;
    const existing = collapsedPaths.get(key);
    if (!existing) {
      collapsedPaths.set(key, edge);
      links.push(edge);
    } else {
      existing.run = (existing.run ?? 1) + (edge.run ?? 1);
      existing.hop = Math.min(existing.hop, edge.hop);
    }
  }
  for (let i = 1; i < walkPath.length; i++) {
    if (walkPath[i - 1].idHex === walkPath[i].idHex) continue;
    links.push({
      source: walkPath[i - 1].idHex,
      target: walkPath[i].idHex,
      type: 'walk',
      mu: 400,
      witnesses: 0,
      hop: 0,
      weight: 1,
      refuted: false,
      rating: 0,
      rd: 0,
      volatility: 0,
      walk: true,
    });
  }
  return { nodes, links };
}

export function fromStar(
  centerId: string,
  centerLabel: string,
  edges: ExploreConsensusRow[],
  walkPath: WalkPathNode[],
): GraphData {
  const nodes = new Map<string, WebNode>();
  nodes.set(centerId, {
    id: centerId,
    label: centerLabel,
    hop: 0,
    walk: walkIdsHas(walkPath, centerId),
  });
  const links: WebEdge[] = [];
  for (const e of edges) {
    const id = e.entity_id_hex || e.entity_label;
    if (id === centerId) continue;
    if (!nodes.has(id)) {
      nodes.set(id, { id, label: e.entity_label || e.type, hop: 1, walk: walkIdsHas(walkPath, id) });
    }
    const source = e.direction === 'in' ? id : centerId;
    const target = e.direction === 'in' ? centerId : id;
    links.push({
      source,
      target,
      type: e.type,
      mu: e.eff_mu,
      witnesses: e.witnesses,
      hop: 1,
      // The entity detail surface carries display μ only. Do not synthesize a
      // browser-side Glicko weight from it; the expanded native web supplies the
      // canonical signed fold and immediately becomes the standing-field layout.
      weight: 0,
      refuted: false,
      rating: 0,
      rd: 0,
      volatility: 0,
      walk: false,
    });
  }
  for (const step of walkPath) {
    if (!nodes.has(step.idHex)) nodes.set(step.idHex, { id: step.idHex, label: step.label, hop: 0, walk: true });
  }
  for (let i = 1; i < walkPath.length; i++) {
    if (walkPath[i - 1].idHex === walkPath[i].idHex) continue;
    links.push({
      source: walkPath[i - 1].idHex,
      target: walkPath[i].idHex,
      type: 'walk',
      mu: 400,
      witnesses: 0,
      hop: 0,
      weight: 1,
      refuted: false,
      rating: 0,
      rd: 0,
      volatility: 0,
      walk: true,
    });
  }
  return { nodes: [...nodes.values()], links };
}

function walkIdsHas(walkPath: WalkPathNode[], id: string) {
  return walkPath.some((n) => n.idHex === id);
}

const endpoint = (end: unknown) => (typeof end === 'string' ? end : (end as WebNode).id);

export type OrphanMode = 'hide' | 'ghost';

export interface GraphClientFilters {
  hiddenRelations?: ReadonlySet<string> | null;
  maxHop?: number | null;
  hiddenTiers?: ReadonlySet<string> | null;
  requireBelief?: boolean;
  orphanMode?: OrphanMode;
  searchQuery?: string;
  egoNodeId?: string | null;
}

export interface FilteredGraphResult {
  data: GraphData;
  visibleNodes: number;
  totalNodes: number;
  visibleLinks: number;
  totalLinks: number;
  orphanCount: number;
  hasNullBelief: boolean;
  availableTiers: [string, number][];
  maxAvailableHop: number;
  searchMatchCount: number;
}

export function tierBucket(tier: number | null | undefined): string {
  if (tier == null || tier <= 0) return '0';
  if (tier === 1) return '1';
  if (tier === 2) return '2';
  if (tier === 3) return '3';
  return '4+';
}

export function tierBucketLabel(bucket: string): string {
  if (bucket === '0') return 'T0 / Atom';
  if (bucket === '4+') return 'T4+';
  return `T${bucket}`;
}

function buildSearchMatcher(query: string): ((label: string) => boolean) | null {
  const trimmed = query.trim();
  if (!trimmed) return null;
  if (trimmed.length >= 2 && trimmed.startsWith('/') && trimmed.lastIndexOf('/') > 0) {
    const last = trimmed.lastIndexOf('/');
    const body = trimmed.slice(1, last);
    const flags = trimmed.slice(last + 1) || 'i';
    try {
      const re = new RegExp(body, flags);
      return (label) => re.test(label);
    } catch {
      /* fall back to case-insensitive substring while typing partial regex */
    }
  }
  const needle = trimmed.toLowerCase();
  return (label) => label.toLowerCase().includes(needle);
}

function hasBeliefCoords(n: WebNode): boolean {
  return Number.isFinite(n.beliefX) && Number.isFinite(n.beliefY) && Number.isFinite(n.beliefZ);
}

/**
 * Pure client-side graph filter with BFS reachability from root (or ego focus) over
 * active edges. Hides or ghosts disconnected orphan clusters, supports hop clamping,
 * tier pills, 4D belief filtering, text/regex highlight, and 1-hop ego isolation.
 */
export function applyGraphFilters(
  raw: GraphData,
  centerId: string,
  filters: GraphClientFilters = {},
): FilteredGraphResult {
  const totalNodes = raw.nodes.length;
  const totalLinks = raw.links.length;
  let maxAvailableHop = 0;
  let hasNullBelief = false;
  const tierCounts = new Map<string, number>();

  for (const n of raw.nodes) {
    if (n.hop > maxAvailableHop) maxAvailableHop = n.hop;
    if (!hasBeliefCoords(n)) hasNullBelief = true;
    const b = tierBucket(n.tier);
    tierCounts.set(b, (tierCounts.get(b) ?? 0) + 1);
  }

  const tierOrder = ['0', '1', '2', '3', '4+'];
  const availableTiers: [string, number][] = tierOrder
    .filter((b) => (tierCounts.get(b) ?? 0) > 0)
    .map((b) => [b, tierCounts.get(b)!]);

  const hiddenRelations = filters.hiddenRelations ?? null;
  const hiddenTiers = filters.hiddenTiers ?? null;
  const maxHop = filters.maxHop ?? null;
  const requireBelief = Boolean(filters.requireBelief);
  const orphanMode: OrphanMode = filters.orphanMode ?? 'hide';
  const egoNodeId = filters.egoNodeId ?? null;
  const matcher = buildSearchMatcher(filters.searchQuery ?? '');

  // 1. Eligible nodes (center and walk nodes stay anchored unless ego isolates another node).
  const eligibleIds = new Set<string>();
  for (const n of raw.nodes) {
    if (n.id === centerId || n.walk || n.id === egoNodeId) {
      eligibleIds.add(n.id);
      continue;
    }
    if (maxHop != null && n.hop > maxHop) continue;
    if (hiddenTiers && hiddenTiers.size > 0 && hiddenTiers.has(tierBucket(n.tier))) continue;
    if (requireBelief && !hasBeliefCoords(n)) continue;
    eligibleIds.add(n.id);
  }

  // 2. Active edges over eligible endpoints.
  let activeEdges = raw.links.filter((l) => {
    const s = endpoint(l.source);
    const t = endpoint(l.target);
    if (!eligibleIds.has(s) || !eligibleIds.has(t)) return false;
    if (l.walk) return true;
    if (hiddenRelations && hiddenRelations.size > 0 && hiddenRelations.has(l.type)) return false;
    if (maxHop != null && l.hop > maxHop) return false;
    return true;
  });

  // 3. Optional 1-hop ego isolation around a clicked subject.
  const egoActive = Boolean(egoNodeId && eligibleIds.has(egoNodeId));
  if (egoActive && egoNodeId) {
    activeEdges = activeEdges.filter((l) => {
      const s = endpoint(l.source);
      const t = endpoint(l.target);
      return s === egoNodeId || t === egoNodeId;
    });
  }

  // 4. BFS reachability from root (or ego focus) over activeEdges.
  const anchor = egoActive && egoNodeId ? egoNodeId : centerId;
  const adj = new Map<string, string[]>();
  for (const l of activeEdges) {
    const s = endpoint(l.source);
    const t = endpoint(l.target);
    let sl = adj.get(s);
    if (!sl) { sl = []; adj.set(s, sl); }
    sl.push(t);
    let tl = adj.get(t);
    if (!tl) { tl = []; adj.set(t, tl); }
    tl.push(s);
  }

  const reachable = new Set<string>([anchor]);
  const queue: string[] = [anchor];
  for (let head = 0; head < queue.length; head++) {
    const cur = queue[head];
    const nexts = adj.get(cur);
    if (!nexts) continue;
    for (const nb of nexts) {
      if (!reachable.has(nb)) {
        reachable.add(nb);
        queue.push(nb);
      }
    }
  }

  let orphanCount = 0;
  for (const n of raw.nodes) {
    if (eligibleIds.has(n.id) && !reachable.has(n.id) && !n.walk) orphanCount++;
  }

  const outNodes: WebNode[] = [];
  let visibleNodes = 0;
  let searchMatchCount = 0;
  for (const n of raw.nodes) {
    if (!eligibleIds.has(n.id)) continue;
    const isReachable = reachable.has(n.id) || Boolean(n.walk);
    if (!isReachable && orphanMode === 'hide') continue;
    const isMatch = matcher ? matcher(n.label) : false;
    if (isReachable && isMatch) searchMatchCount++;
    if (isReachable) visibleNodes++;
    outNodes.push({
      ...n,
      ghost: !isReachable,
      highlighted: isReachable && isMatch,
      dimmed: Boolean(matcher) && isReachable && !isMatch && n.id !== anchor,
    });
  }

  const outNodeSet = new Set(outNodes.map((n) => n.id));
  const outLinks: WebEdge[] = [];
  let visibleLinks = 0;
  for (const l of activeEdges) {
    const s = endpoint(l.source);
    const t = endpoint(l.target);
    if (!outNodeSet.has(s) || !outNodeSet.has(t)) continue;
    const isReachable = (reachable.has(s) && reachable.has(t)) || Boolean(l.walk);
    if (!isReachable && orphanMode === 'hide') continue;
    if (isReachable) visibleLinks++;
    outLinks.push({
      ...l,
      ghost: !isReachable,
      dimmed: Boolean(matcher) && isReachable && !outNodes.some((n) => (n.id === s || n.id === t) && n.highlighted),
    });
  }

  return {
    data: { nodes: outNodes, links: outLinks },
    visibleNodes,
    totalNodes,
    visibleLinks,
    totalLinks,
    orphanCount,
    hasNullBelief,
    availableTiers,
    maxAvailableHop,
    searchMatchCount,
  };
}

/** Drop strands of hidden relations, then prune nodes unreachable from centerId. */
export function withoutRelations(data: GraphData, hidden: ReadonlySet<string> | null, centerId: string): GraphData {
  if (!hidden || hidden.size === 0) return data;
  return applyGraphFilters(data, centerId, { hiddenRelations: hidden, orphanMode: 'hide' }).data;
}

export function relationCounts(links: WebEdge[]): [string, number][] {
  const counts = new Map<string, number>();
  for (const l of links) counts.set(l.type, (counts.get(l.type) ?? 0) + 1);
  return [...counts].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
}
