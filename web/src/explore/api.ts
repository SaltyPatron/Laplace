import { apiGet, apiGetArrayBuffer, apiPost, type ApiOptions, type PreflightQuoteResponse } from '../api/client';
import type {
  BillingReceipt,
  ExploreAdjacencyResponse,
  ExplorePeer,
  ExploreCatalogResponse,
  ExploreCooccurrenceResponse,
  ExploreEntityDetailResponse,
  ExploreEntityPreviewResponse,
  ExploreGraphResponse,
  ExploreHighwayResponse,
  ExploreNotFoundResponse,
  ExploreResolveResponse,
  ExploreTrainingExportDetailResponse,
  GraphEdgeFamily,
  SalientFactRow,
  StorageProofResponse,
  UnicodeCloudResponse,
  UnicodePointResponse,
} from './types';

export interface DecomposeResponse {
  text: string;
  root_id_hex: string;
  natural_unit_ordinal: number;
  nodes: { ordinal: number; id_hex: string; label: string; tier: number; text_offset: number; text_length: number }[];
}

export function exploreCatalog(opts: ApiOptions = {}, fresh = false, includeRelations = true) {
  const params = new URLSearchParams();
  if (fresh) params.set('fresh', 'true');
  if (!includeRelations) params.set('include_relations', 'false');
  const qs = params.toString();
  return apiGet<ExploreCatalogResponse>(qs ? `/v1/explore/catalog?${qs}` : '/v1/explore/catalog', opts);
}

export function exploreResolve(reference: string, opts: ApiOptions = {}) {
  return apiGet<ExploreResolveResponse>(
    `/v1/explore/resolve?reference=${encodeURIComponent(reference)}`,
    opts,
  );
}

export function explorePreview(idHex: string, opts: ApiOptions = {}) {
  return apiGet<ExploreEntityPreviewResponse>(`/v1/explore/entities/${idHex}/preview`, opts);
}

export interface BranchPage {
  id_hex: string;
  offset: number;
  total: number;
  vertices: { tier: number; ordinal: number; child_id_hex: string; run_length: number; flags: string }[];
}

export function exploreLabels(ids: string[], maxTier: number, opts: ApiOptions) {
  return apiPost<Record<string, string | null>>('/v1/explore/entities/labels?max_tier=' + maxTier, ids, opts);
}

export interface ParentPage {
  id_hex: string;
  offset: number;
  parent_ids: string[];
  has_more: boolean;
}

export function exploreParents(idHex: string, offset: number, limit: number, opts: ApiOptions) {
  return apiGet<ParentPage>(`/v1/explore/entities/${idHex}/parents?offset=${offset}&limit=${limit}`, opts);
}

export function exploreBranch(idHex: string, offset: number, limit: number, opts: ApiOptions) {
  return apiGet<BranchPage>(`/v1/explore/entities/${idHex}/branch?offset=${offset}&limit=${limit}`, opts);
}

export function exploreNotFound(reference: string, opts: ApiOptions = {}) {
  return apiGet<ExploreNotFoundResponse>(
    `/v1/explore/notfound?reference=${encodeURIComponent(reference)}`,
    opts,
  );
}

export interface ExploreGraphWalkFilter {
  families?: GraphEdgeFamily[];
  min_tier?: number;
  max_tier?: number;
  min_witnesses?: number;
}

export interface ExploreEntityQuery extends ExploreGraphWalkFilter {
  lexicon_rounds?: number;
  full?: boolean;
  consensus_limit?: number;
  evidence_limit?: number;
  hops?: number;
  fanout?: number;
  max_nodes?: number;
}

export function buildExploreEntityPath(idHex: string, params?: ExploreEntityQuery): string {
  const qs = new URLSearchParams();
  if (params?.lexicon_rounds != null) qs.set('lexicon_rounds', String(params.lexicon_rounds));
  if (params?.full) qs.set('full', 'true');
  if (!params?.full && params?.consensus_limit != null) qs.set('consensus_limit', String(params.consensus_limit));
  if (!params?.full && params?.evidence_limit != null) qs.set('evidence_limit', String(params.evidence_limit));
  if (params?.hops != null && params.hops > 0) qs.set('hops', String(params.hops));
  if (params?.fanout != null && params.fanout > 0 && (params.full || (params.hops != null && params.hops > 0) || params.fanout !== 24))
    qs.set('fanout', String(params.fanout));
  if (params?.hops != null && params.hops > 0 && params?.max_nodes != null && params.max_nodes > 0)
    qs.set('max_nodes', String(params.max_nodes));
  if (params?.hops != null && params.hops > 0) {
    if (params.families && params.families.length > 0 && params.families.length < 3)
      qs.set('families', params.families.join(','));
    if (params.min_tier != null && params.min_tier >= 0) qs.set('min_tier', String(params.min_tier));
    if (params.max_tier != null && params.max_tier >= 0) qs.set('max_tier', String(params.max_tier));
    if (params.min_witnesses != null && params.min_witnesses > 0) qs.set('min_witnesses', String(params.min_witnesses));
  }
  const suffix = qs.toString();
  return `/v1/explore/entities/${idHex.toLowerCase()}${suffix ? `?${suffix}` : ''}`;
}

export function exploreEntity(idHex: string, opts: ApiOptions = {}, params?: ExploreEntityQuery) {
  return apiGet<ExploreEntityDetailResponse>(buildExploreEntityPath(idHex, params), opts);
}

export interface ExploreExportRequestBody extends ExploreGraphWalkFilter {
  full?: boolean;
  consensus_limit?: number;
  evidence_limit?: number;
  members_limit?: number;
  peers_limit?: number;
  include_members?: boolean;
  include_peers?: boolean;
  include_graph?: boolean;
  hops?: number;
  fanout?: number;
  max_nodes?: number;
}

export function exploreExport(
  idHex: string,
  body: ExploreExportRequestBody,
  opts: ApiOptions = {},
) {
  return apiPost<ExploreTrainingExportDetailResponse>(
    `/v1/explore/entities/${idHex}/export`,
    body,
    opts,
  );
}

export function exploreDecompose(text: string, opts: ApiOptions = {}) {
  return apiPost<DecomposeResponse>('/v1/explore/decompose', { text }, opts);
}

export function exploreStorageProof(text: string, opts: ApiOptions = {}) {
  return apiPost<StorageProofResponse>('/v1/explore/storage-proof', { text }, opts);
}

export function exploreNeighbors(idHex: string, k = 10, opts: ApiOptions = {}) {
  return apiGet<{
    neighbors: {
      id_hex: string;
      structural: {
        neighbor: string;
        geodesic?: number | null;
        frechet?: number | null;
        axis: string;
        neighbor_id_hex?: string | null;
        x?: number | null;
        y?: number | null;
        z?: number | null;
        m?: number | null;
        radius?: number | null;
      }[];
      semantic: SalientFactRow[];
    };
    billing?: BillingReceipt | null;
  }>(`/v1/explore/entities/${idHex}/neighbors?k=${k}`, opts);
}

export function explorePeers(idHex: string, limit = 100, opts: ApiOptions = {}) {
  return apiGet<{
    peers: {
      id_hex: string;
      peers: ExplorePeer[];
      peer_scope?: string | null;
      truncated?: boolean | null;
      limit?: number | null;
    };
    billing?: BillingReceipt | null;
  }>(`/v1/explore/entities/${idHex}/peers?limit=${limit}`, opts);
}

export function exploreMembers(idHex: string, limit = 100, opts: ApiOptions = {}) {
  return apiGet<{
    members: {
      id_hex: string;
      truncated?: boolean | null;
      limit?: number | null;
      members: { member_id_hex: string; member_label: string; kind: string; eff_mu: number; witnesses: number }[];
    };
    billing?: BillingReceipt | null;
  }>(`/v1/explore/entities/${idHex}/members?limit=${limit}`, opts);
}

export interface ShapePoint4D {
  ordinal: number;
  child_id?: string | null;
  child_label?: string | null;
  x: number;
  y: number;
  z: number;
  m: number;
}

export interface ExploreShapeSide {
  location?: { x: number; y: number; z: number; m: number; radius: number; hilbert?: string | null } | null;
  reference: string;
  entity_id_hex: string;
  label: string;
  tier: number;
  exists: boolean;
  points: ShapePoint4D[];
}

export interface ExploreShapeComparisonResponse {
  id: string;
  object: string;
  created: number;
  x: ExploreShapeSide;
  y: ExploreShapeSide;
  frechet_distance: number | null;
  dtw_distance: number | null;
  hausdorff_distance: number | null;
}

export function exploreShape(x: string, y: string, opts: ApiOptions = {}) {
  return apiGet<ExploreShapeComparisonResponse>(
    `/v1/explore/shape?x=${encodeURIComponent(x)}&y=${encodeURIComponent(y)}`,
    opts,
  );
}

export function exploreContainers(idHex: string, maxHops = 3, limit = 50, opts: ApiOptions = {}, offset = 0) {
  return apiGet<{
    containers: {
      id_hex: string;
      containers: {
        entity_id_hex: string;
        entity_label: string;
        tier: number;
        type: string | null;
        hops: number;
        source_id_hex?: string | null;
        source_label?: string | null;
      }[];
      total_count?: number | null;
      offset?: number;
    };
    billing?: BillingReceipt | null;
  }>(`/v1/explore/entities/${idHex}/containers?max_hops=${maxHops}&limit=${limit}&offset=${offset}`, opts);
}

export function exploreConsensusGraph(
  idHex: string,
  hops = 4,
  fanout = 24,
  maxNodes = 256,
  opts: ApiOptions = {},
  filter?: ExploreGraphWalkFilter,
) {
  const qs = new URLSearchParams({
    hops: String(hops),
    fanout: String(fanout),
    max_nodes: String(maxNodes),
  });
  if (filter?.families && filter.families.length > 0 && filter.families.length < 3)
    qs.set('families', filter.families.join(','));
  if (filter?.min_tier != null && filter.min_tier >= 0) qs.set('min_tier', String(filter.min_tier));
  if (filter?.max_tier != null && filter.max_tier >= 0) qs.set('max_tier', String(filter.max_tier));
  if (filter?.min_witnesses != null && filter.min_witnesses > 0) qs.set('min_witnesses', String(filter.min_witnesses));
  return apiGet<{
    graph: ExploreGraphResponse;
    billing?: BillingReceipt | null;
  }>(`/v1/explore/entities/${idHex}/graph?${qs.toString()}`, opts);
}

export async function preflight(serviceId: string, tenant: string, units = 1) {
  return apiPost<PreflightQuoteResponse>(
    '/v1/billing/preflight',
    { service_id: serviceId, units, tenant },
    { tenant },
  );
}

export function exploreMesh(idHex: string, opts: ApiOptions, relations: number, members: number) {
  return apiGet<import('./mesh/types').MeshResponse>(`/v1/explore/entities/${idHex}/mesh?relations=${relations}&members=${members}`, opts);
}

export function exploreModalities(opts?: ApiOptions) {
  return apiGet<{ text: number; chess: number; models: number; multilingual: number; documents: number }>(
    '/v1/explore/modalities', opts);
}

export function exploreSourceRoster(idHex: string, limit = 40, opts?: ApiOptions) {
  return apiGet<{ rows: import('./types').SourceRosterRow[] }>(
    `/v1/explore/sources/${idHex}/roster?limit=${limit}`, opts);
}

export function exploreUnicodeCloud(opts: ApiOptions = {}) { return apiGet<UnicodeCloudResponse>('/v1/explore/unicode/cloud', opts); }
export function exploreUnicodePoint(codepoint: number, opts: ApiOptions = {}) { return apiGet<UnicodePointResponse>(`/v1/explore/unicode/${codepoint}`, opts); }

export function exploreUnicodePositions(receipt: string, opts: ApiOptions = {}) { return apiGetArrayBuffer(`/v1/explore/unicode/positions/${encodeURIComponent(receipt)}.bin`, opts); }

export function exploreNextTo(idHex: string, limit = 24, opts: ApiOptions = {}, offset = 0) {
  return apiGet<ExploreAdjacencyResponse>(`/v1/explore/entities/${idHex}/next-to?limit=${limit}&offset=${offset}`, opts);
}

export function exploreOccursWith(idHex: string, limit = 24, opts: ApiOptions = {}, offset = 0) {
  return apiGet<ExploreCooccurrenceResponse>(`/v1/explore/entities/${idHex}/occurs-with?limit=${limit}&offset=${offset}`, opts);
}

export function exploreHighway(division?: string | null, limit = 50, offset = 0, opts: ApiOptions = {}) {
  const params = new URLSearchParams();
  if (division) params.set('division', division);
  params.set('limit', String(limit));
  params.set('offset', String(offset));
  return apiGet<ExploreHighwayResponse>(`/v1/explore/highway?${params.toString()}`, opts);
}
