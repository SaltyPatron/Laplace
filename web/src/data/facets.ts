/**
 * Facet reads on the entity contract (web/docs/entity-contract.md).
 *
 * readFacet() uses the contract endpoint (/v1/entities/{id}/{facet}) when /v1/capabilities advertises
 * entity_facets as live; otherwise it adapts today's explore endpoints into strands, so every lens is written
 * once, against the contract.
 * A facet with no backend read at all throws FacetUnavailable, and the lens says so instead of inventing data.
 */
import { useAppStore } from '../store';
import { orderedPaths } from './occurrence';
import { apiGet, apiGetCached, type ApiOptions } from '../api/client';
import { exploreContainers, exploreEntity, exploreNeighbors, exploreNextTo, exploreOccursWith, type ExploreEntityQuery } from '../explore/api';
import type { ExploreEntityResponse, ExploreSpiderRow, LabeledEvidenceItem } from '../explore/types';
import type { EntityRef, Facet, FacetName, FacetQuery, Identity, Spider, Strand, StrandState } from './contract';

export class FacetUnavailable extends Error {
  constructor(public readonly facet: FacetName) { super(`The ${facet} read is not available on this host yet.`); }
}

const NEUTRAL_RATING = 1500;
const NEUTRAL_CONFIDENCE = 0.5;
const ref = (id: string, label: string | null | undefined, tier = 0, kind?: string | null): EntityRef => ({ id: id.toLowerCase(), label: label ?? '', tier, kind: kind ?? undefined });

/** Normalize either Glicko conservative rating (1500 neutral) or lp_confidence probability (0.5 neutral) to (0, 1). */
function toConfidence(value: number | null | undefined): number | null {
  if (value == null || !Number.isFinite(value)) return null;
  if (value >= 0 && value <= 1.5) return Math.max(0, Math.min(1, value));
  return 1 / (1 + Math.pow(10, (NEUTRAL_RATING - value) / 400));
}

/** Folded standing → state. Conservative standing above neutral (1500 or p > 0.5) confirms; no witnesses means nothing folded. */
function stateOf(standingOrMu: number | null | undefined, witnesses: number | null | undefined): StrandState {
  if (!witnesses) return 'prior';
  if (standingOrMu == null) return 'thin';
  const threshold = standingOrMu <= 1.5 ? NEUTRAL_CONFIDENCE : NEUTRAL_RATING;
  return standingOrMu > threshold ? 'confirmed' : 'thin';
}

function query(q: FacetQuery = {}) {
  const params = new URLSearchParams();
  if (q.cursor) params.set('cursor', q.cursor);
  if (q.limit) params.set('limit', String(q.limit));
  for (const kind of q.kind ?? []) params.append('kind', kind);
  for (const witness of q.witness ?? []) params.append('witness', witness);
  if (q.minStrength != null) params.set('min_strength', String(q.minStrength));
  for (const state of q.state ?? []) params.append('state', state);
  const text = params.toString();
  return text ? `?${text}` : '';
}

// Coalesce and briefly cache capability metadata so every entity tab/facet does not re-probe.
async function servesContract(opts: ApiOptions): Promise<boolean> {
  opts.signal?.throwIfAborted();
  const capabilities = await apiGetCached<{ endpoints?: { entity_facets?: { status?: string } } }>(
    '/v1/capabilities', 60_000, { tenant: opts.tenant, operatorToken: opts.operatorToken });
  opts.signal?.throwIfAborted();
  return capabilities.endpoints?.entity_facets?.status === 'live';
}

function scope(opts: ApiOptions) {
  const state = useAppStore.getState();
  return JSON.stringify([state.authorityRevision, opts.tenant ?? state.tenant, opts.quoteId, opts.session]);
}

export const readEntity = (id: string, opts: ApiOptions = {}, params?: ExploreEntityQuery) => entity(id, opts, params ?? {});
type EntityRead = { controller: AbortController; pending: Promise<ExploreEntityResponse>; readers: number };
const pendingEntities = new Map<string, EntityRead>();
const settledEntities = new Map<string, { value: ExploreEntityResponse; expiresAt: number }>();
const ENTITY_CACHE_TTL_MS = 15_000;
const ENTITY_CACHE_MAX = 32;
// The lenses share one subject snapshot. A second field expansion is a
// separate selection and must not block identity, direct claims or readings.
async function entity(id: string, opts: ApiOptions, params: ExploreEntityQuery = { lexicon_rounds: 1 }) {
  const { signal } = opts;
  signal?.throwIfAborted();
  const key = JSON.stringify([scope(opts), id.toLowerCase(), params ?? null]);
  if (!opts.operatorToken) {
    const cached = settledEntities.get(key);
    if (cached && cached.expiresAt > Date.now()) return cached.value;
    if (cached) settledEntities.delete(key);
  }
  let entry = opts.operatorToken ? undefined : pendingEntities.get(key);
  if (!entry) {
    const controller = new AbortController();
    const pending = exploreEntity(id.toLowerCase(), { ...opts, signal: controller.signal }, params).then(result => {
      if (result.entity.id_hex.toLowerCase() !== id.toLowerCase()) throw new Error('Unexpected entity identity.');
      if (!opts.operatorToken) {
        settledEntities.set(key, { value: result.entity, expiresAt: Date.now() + ENTITY_CACHE_TTL_MS });
        while (settledEntities.size > ENTITY_CACHE_MAX) {
          const oldest = settledEntities.keys().next().value as string | undefined;
          if (oldest === undefined) break;
          settledEntities.delete(oldest);
        }
      }
      return result.entity;
    });
    entry = { controller, pending, readers: 0 };
    if (!opts.operatorToken) pendingEntities.set(key, entry);
    const clear = () => { if (pendingEntities.get(key) === entry) pendingEntities.delete(key); };
    void pending.then(clear, clear);
  }
  const active = entry;
  active.readers++;
  let released = false;
  function release() {
    if (released) return;
    released = true;
    if (--active.readers === 0) {
      if (pendingEntities.get(key) === active) pendingEntities.delete(key);
      active.controller.abort();
    }
  }
  signal?.addEventListener('abort', release, { once: true });
  try {
    const data = await active.pending;
    signal?.throwIfAborted();
    return data;
  } finally {
    signal?.removeEventListener('abort', release);
    release();
  }
}

export async function readIdentity(id: string, opts: ApiOptions = {}): Promise<Identity> {
  if (await servesContract(opts)) {
    const identity = await apiGet<Identity>(`/v1/entities/${id}`, opts);
    if (identity.ref.id.toLowerCase() !== id.toLowerCase()) throw new Error('Unexpected subject identity.');
    return identity;
  }
  const e = await entity(id, opts);
  const p = e.physicalities.length === 1 ? e.physicalities[0] : undefined;
  return {
    ref: ref(e.id_hex, e.label, e.tier ?? 0, e.category ?? e.type),
    physicalities: e.physicalities,
    constituents: e.constituents,
    coord: p ? [p.x, p.y, p.z, p.m] : null,
    hilbert: e.hilbert ?? null,
    banks: e.banks ?? null,
    size: e.constituents.length,
    exists: e.exists,
    highwayList: e.highway_list ?? null,
    highwaySay: e.highway_say ?? null,
    statement: e.statement ?? null,
  };
}

export async function readFacet(id: string, facet: FacetName, q: FacetQuery = {}, opts: ApiOptions = {}): Promise<Facet> {
  return await servesContract(opts)
    ? await apiGet<Facet>(`/v1/entities/${id}/${facet}${query(q)}`, opts)
    : await adapt(id, facet, q, opts);
}

function spidersFromApi(rows?: ExploreSpiderRow[] | null): Spider[] {
  if (!rows || rows.length === 0) return [];
  return rows.map((item) => ({
    witness: ref(item.witness_id_hex, item.witness_label),
    trust: Number.isFinite(item.trust) ? item.trust.toFixed(2) : '—',
    count: item.games,
    lineage: item.lineage_id_hex ?? undefined,
    score: item.score,
    position: item.position ?? undefined,
  }));
}

function spidersFor(evidence: LabeledEvidenceItem[], typeLabel: string, objectId: string): Spider[] {
  const bySource = new Map<string, Spider>();
  for (const item of evidence) {
    if (item.object_id?.toLowerCase() !== objectId.toLowerCase() || item.type_label !== typeLabel || !item.source_id) continue;
    const key = item.source_id;
    const prior = bySource.get(key);
    const count = (item.games ?? item.observation_count ?? 1) + (prior?.count ?? 0);
    bySource.set(key, {
      witness: ref(item.source_id, item.source_label),
      trust: item.trust != null ? item.trust.toFixed(2) : '—',
      count,
      lineage: item.dependence_root ?? undefined,
      score: item.score ?? undefined,
      position: item.position ?? undefined,
    });
  }
  return [...bySource.values()];
}

function envelope(e: EntityRef, facet: FacetName, items: Strand[], truncated = false, total: number | null = items.length): Facet {
  const sources = new Map<string, Spider>();
  for (const strand of items) for (const spider of strand.spiders) if (!sources.has(spider.witness.id)) sources.set(spider.witness.id, spider);
  return { entity: e, facet, items, total: truncated ? null : total, cursor: null, truncated, sources: [...sources.values()] };
}

export const readCompleteMeanings = (id: string, opts: ApiOptions, rounds: 1 | 2) =>
  adapt(id, 'means', {}, opts, { lexicon_rounds: rounds, consensus_limit: -1, evidence_limit: -1 });

async function adapt(id: string, facet: FacetName, q: FacetQuery, opts: ApiOptions, expansion?: ExploreEntityQuery): Promise<Facet> {
  switch (facet) {
    case 'made-of': {
      const e = await entity(id, opts);
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.type);
      const paths = orderedPaths(e);
      if (!paths) throw new Error('Ordered vertices by tier are unavailable for this entity.');
      const items = paths.flatMap(path => path.parts.map<Strand>((c) => ({
        pathTier: path.tier,
        from, to: ref(c.child_id_hex, c.child_label), kind: 'contains', strength: c.run_length, uncertainty: null,
        state: 'structural', spiders: [], position: c.ordinal, run: c.run_length,
      })));
      return envelope(from, facet, items);
    }
    case 'appears-in': {
      const limit = q.limit ?? 50;
      const offset = q.cursor ? Math.max(0, Number.parseInt(q.cursor, 10) || 0) : 0;
      const [e, read] = await Promise.all([entity(id, opts), exploreContainers(id, 1, limit, opts, offset)]);
      if (read.containers.id_hex.toLowerCase() !== id.toLowerCase()) throw new Error('Unexpected container subject.');
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.type);
      const items = read.containers.containers.map<Strand>((c) => {
        const spiders: Spider[] = c.source_id_hex
          ? [{ witness: ref(c.source_id_hex, c.source_label), trust: '—', count: 1 }]
          : [];
        return {
          from,
          to: ref(c.entity_id_hex, c.entity_label, c.tier, c.type),
          kind: 'contained-in',
          strength: null,
          uncertainty: null,
          state: 'structural',
          spiders,
        };
      });
      const total = read.containers.total_count ?? null;
      const nextOffset = offset + items.length;
      const hasMore = items.length > 0 && (total != null ? nextOffset < total : items.length >= limit);
      const env = envelope(from, facet, items, hasMore, total);
      return {
        ...env,
        total: total ?? env.total,
        cursor: hasMore ? String(nextOffset) : null,
      };
    }
    case 'means': {
      const e = await entity(id, opts, expansion);
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.type);
      const readings = e.lexicon?.readings ?? [];
      const readingItems: Strand[] = readings.map((reading) => {
        if (!reading.target_id || !reading.claim_id)
          throw new Error('This reading did not include the target and claim identities.');
        return {
          from,
          to: ref(reading.target_id, reading.text),
          kind: `attested:${reading.relation}`,
          via: reading.anchor_id && reading.anchor_id !== from.id ? ref(reading.anchor_id, reading.via) : undefined,
          claimId: reading.claim_id,
          bindings: reading.claim_ids.filter(id => id !== reading.claim_id),
          strength: toConfidence(reading.standing),
          uncertainty: null,
          state: stateOf(reading.standing, reading.witnesses),
          spiders: spidersFromApi(reading.spiders),
        };
      });

      const rows = [...e.consensus_out.map((r) => ({ r, out: true })), ...e.consensus_in.map((r) => ({ r, out: false }))];
      const consensusItems: Strand[] = [];
      for (const { r, out } of rows) {
        const other = ref(r.entity_id_hex, r.entity_label);
        const directSpiders = spidersFromApi(r.spiders);
        consensusItems.push({
          claimId: r.claim_id_hex ?? undefined,
          from: out ? from : other,
          to: out ? other : from,
          kind: `attested:${r.type}`,
          strength: toConfidence(r.eff_mu),
          uncertainty: null,
          state: stateOf(r.eff_mu, r.witnesses),
          spiders: directSpiders.length > 0
            ? directSpiders
            : (out ? spidersFor(e.evidence, r.type, r.entity_id_hex) : []),
        });
      }
      consensusItems.sort((a, b) => (b.strength ?? -Infinity) - (a.strength ?? -Infinity));
      const truncated = Boolean(e.scan?.consensus_out_truncated || e.scan?.consensus_in_truncated || e.scan?.evidence_truncated);
      return { ...envelope(from, facet, [...readingItems, ...consensusItems], truncated), canReadAll: truncated && !expansion };
    }
    case 'shape': {
      const [e, read] = await Promise.all([entity(id, opts), exploreNeighbors(id, q.limit ?? 12, opts)]);
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.type);
      if (read.neighbors.id_hex.toLowerCase() !== id.toLowerCase()) throw new Error('Unexpected neighbor subject.');
      const items = read.neighbors.structural.filter((n) => n.neighbor_id_hex).map<Strand>((n) => ({
        from, to: ref(n.neighbor_id_hex!, n.neighbor), kind: 'shape-similar',
        strength: null, distances: { geodesic:n.geodesic, frechet:n.frechet },
        uncertainty: null, state: 'structural', spiders: [],
      }));
      return envelope(from, facet, items, read.neighbors.structural.length >= (q.limit ?? 12) || items.length < read.neighbors.structural.length);
    }
    case 'next-to': {
      const limit = q.limit ?? 24;
      const offset = Number(q.cursor ?? 0);
      const [e, read] = await Promise.all([entity(id, opts), exploreNextTo(id, limit, opts, offset)]);
      if (read.id_hex.toLowerCase() !== id.toLowerCase() || read.offset !== offset
        || typeof read.precedes_more !== 'boolean' || typeof read.follows_more !== 'boolean')
        throw new Error('The server did not confirm this relationship page.');
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.category ?? e.type);
      const items = read.items.map<Strand>((item) => {
        const peer = ref(item.peer_id_hex, item.peer_label);
        const precedes = item.direction === 'precedes';
        return {
          from: precedes ? peer : from,
          to: precedes ? from : peer,
          kind: precedes ? 'precedes' : 'follows',
          strength: null,
          occurrences: item.occurrences,
          paths: item.paths,
          uncertainty: null,
          state: 'structural',
          spiders: [],
        };
      });
      const more = read.precedes_more || read.follows_more;
      const groups = [
        { label: 'Before', count: items.filter(s => s.kind === 'precedes').length, more: read.precedes_more },
        { label: 'After', count: items.filter(s => s.kind === 'follows').length, more: read.follows_more },
      ];
      return { ...envelope(from, facet, items, more, null), relationPage: { offset, groups },
        cursor: more ? String(offset + limit) : null };
    }
    case 'occurs-with': {
      const limit = q.limit ?? 24;
      const offset = Number(q.cursor ?? 0);
      const [e, read] = await Promise.all([entity(id, opts), exploreOccursWith(id, limit, opts, offset)]);
      if (read.id_hex.toLowerCase() !== id.toLowerCase() || read.offset !== offset
        || typeof read.has_more !== 'boolean')
        throw new Error('The server did not confirm this relationship page.');
      const from = ref(e.id_hex, e.label, e.tier ?? 0, e.category ?? e.type);
      const items = read.items.map<Strand>((item) => ({
        from,
        to: ref(item.peer_id_hex, item.peer_label),
        kind: 'co-occurs',
        strength: null,
        paths: item.co_paths,
        uncertainty: null,
        state: 'structural',
        spiders: [],
      }));
      const groups = [{ label: 'Peers', count: items.length, more: read.has_more }];
      return { ...envelope(from, facet, items, read.has_more, read.has_more ? null : offset + items.length),
        relationPage: { offset, groups }, cursor: read.has_more ? String(offset + limit) : null };
    }
  }
}
