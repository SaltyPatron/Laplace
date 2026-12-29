import type { ExploreSpiderRow, ResponseField } from '../query/types';

export type { ExploreSpiderRow };

export interface ExploreStatementPart {
  id: string;
  label: string;
  gloss?: string | null;
  role: string;
  said: number;
  run: number;
}

export interface ExploreStatementView {
  parts: ExploreStatementPart[];
  rating?: number | null;
  deviation?: number | null;
  confidence?: number | null;
  matches: number;
  witnesses: number;
}

export interface SubstrateCount { metric: string; value: number | null; }
export interface ConsensusHealth {
  evidenceRows: number | null;
  consensusRows: number;
  dedupRatio?: number | null;
  avgWitnesses?: number | null;
  maxWitnesses?: number | null;
}
export interface VisualizationEdge {
  subjectIdHex: string;
  subject: string;
  typeIdHex: string;
  type: string;
  objectIdHex: string;
  object: string;
  effectiveMu: number;
  witnesses: number;
}
export interface ExploreSourceRow {
  record_id_hex?: string | null;
  registration_count?: number | null;
  trunk_parts?: number | null;
  trust?: number | null;
  witness_kind?: 'corpus' | 'sub_witness' | 'system' | 'adhoc' | string | null;
  parent_witness_hex?: string | null;
  sub_witness_count?: number | null;
  source_slug?: string | null;
  key: string;
  evidence: number | null;
  content: number | null;
  stage?: string | null;
  layer?: string | null;
  role?: string | null;
  id_hex?: string | null;
}

export interface SourceRosterRow {
  subject_id: string;
  subject: string;
  relation: string;
  object_id: string;
  object: string;
  observations: number;
}
export interface ExploreStageSourceRow {
  cli: string;
  layer?: string | null;
  role?: string | null;
  links?: string | null;
  source_key?: string | null;
  evidence?: number | null;
}
export interface ExploreStageRow {
  stage: string;
  order: number;
  law?: string | null;
  sources: ExploreStageSourceRow[];
}
export interface ExploreCatalogResponse {
  captured_at?: string | null;
  multi_match_claim_count?: number | null;
  counts: SubstrateCount[];
  consensus?: ConsensusHealth | null;
  multi_source_entity_count?: number | null;
  top_relations: VisualizationEdge[];
  sources: ExploreSourceRow[];
  stages: ExploreStageRow[];
  featured_refs: string[];
}
export interface SalientFactRow {
  type: string;
  fact: string;
  eff_mu: number;
  witnesses: number;
}
export interface ExploreResolveResponse {
  id_hex: string;
  label: string;
  ref_kind: string;
  exists: boolean;
  preview_facts: SalientFactRow[];
}
export interface ExploreEntityPreviewResponse {
  id_hex: string;
  label: string;
  tier?: number | null;
  type?: string | null;
  exists: boolean;
  evidence_count: number;
  preview_facts: SalientFactRow[];
  category?: string | null;
  highway_list?: string | null;
  highway_say?: string | null;
  banks?: Record<string, string> | null;
  hilbert?: string | null;
  entity_mask?: number | null;
  path_mask?: string | null;
  statement?: ExploreStatementView | null;
}
export interface DecomposeNodeRow {
  ordinal: number;
  id_hex: string;
  label: string;
  tier: number;
  text_offset: number;
  text_length: number;
}

export interface StorageProofPackedVertexRow {
  vertex: number;
  logical_ordinal: number;
  x: number;
  y: number;
  z: number;
  m: number;
  child_id_hex: string;
  child_label: string;
  child_tier: number;
  run_length: number;
  /** Laplace-Native lp_vertex: what the vertex is within the path (LP_SAID_*), how a claim was said, its place. */
  said: number;
  outcome: number;
  position: number;
  spare: number;
}
export interface StorageProofRealizedVertexRow {
  ordinal: number;
  child_id_hex: string;
  child_label: string;
  child_tier: number;
  x: number;
  y: number;
  z: number;
  m: number;
  radius: number;
}
export interface StorageProofNodeRow {
  ordinal: number;
  parent_ordinal?: number | null;
  id_hex: string;
  label: string;
  tier: number;
  atom?: number | null;
  ducet_rank?: number | null;
  text_offset: number;
  text_length: number;
  x: number;
  y: number;
  z: number;
  m: number;
  radius: number;
  hilbert_hex: string;
  packed_vertices: StorageProofPackedVertexRow[];
  realized_vertices: StorageProofRealizedVertexRow[];
}
export interface StorageProofInvariantRow {
  key: string;
  label: string;
  passed: boolean;
  observed: string;
}
export interface StorageProofResponse {
  text: string;
  root_id_hex: string;
  natural_unit_ordinal: number;
  atom_window: number;
  perfcache_receipt_hex: string;
  database_perfcache_receipt_hex?: string | null;
  database_perfcache_error?: string | null;
  perfcache_aligned?: boolean | null;
  invariants: StorageProofInvariantRow[];
  nodes: StorageProofNodeRow[];
}
export interface ExploreAnchorNeighborRow {
  axis: string;
  id_hex: string;
  label: string;
  tier?: number | null;
  geodesic?: number | null;
  frechet?: number | null;
}
export interface ExploreSuggestion {
  surface: string;
  id_hex: string;
  distance: number;
}
export interface ExploreNotFoundResponse {
  reference: string;
  word_id_hex: string;
  exists: boolean;
  coord: number[];
  decomposition: DecomposeNodeRow[];
  neighbors: ExploreAnchorNeighborRow[];
  suggestions: ExploreSuggestion[];
  did_you_mean?: string | null;
}
export interface ExplorePhysicalityRow {
  vertices?: ExploreConstituentRow[] | null;
  tier?: number | null;
  type?: number | null;
  x: number;
  y: number;
  z: number;
  m: number;
  radius: number;
  n_constituents: number;
}
export interface ExploreConsensusRow {
  direction: string;
  type: string;
  entity_id_hex: string;
  entity_label: string;
  eff_mu: number;
  witnesses: number;
  claim_id_hex?: string | null;
  spiders?: ExploreSpiderRow[] | null;
}
export interface ExploreSenseRow {
  sense_id_hex: string;
  synset_id_hex: string;
  synset_label: string;
  eff_mu: number;
  witnesses: number;
}
export interface ExploreConstituentRow {
  ordinal: number;
  child_id_hex: string;
  child_label: string;
  run_length: number;
  flags: number;
}
/** Packed trajectory vertex — identity-space XYZ; M/RLE/flags are paint. */
export interface ExplorePackedVertexRow {
  ordinal: number;
  x: number;
  y: number;
  z: number;
  m: number;
  child_id_hex: string;
  run_length: number;
  flags: number;
}
/** Realized curve vertex — child live coords (public.laplace_curves). */
export interface ExploreRealizedVertexRow {
  ordinal: number;
  x: number;
  y: number;
  z: number;
  m: number;
  child_id_hex: string;
  child_label: string;
  radius: number;
}
export interface LabeledEvidenceItem {
  type_id: string | null;
  type_label: string;
  object_id: string;
  object_label: string;
  source_id: string | null;
  source_label: string;
  context_id?: string | null;
  outcome: number | null;
  observation_count: number | null;
  eff_mu?: number | null;
  witness_count?: number | null;
  claim_id?: string | null;
  games?: number | null;
  tokens?: number | null;
  score?: number | null;
  trust?: number | null;
  dependence_root?: string | null;
  position?: number | null;
}
export type GraphEdgeFamily = 'consensus' | 'attestation' | 'path';

export interface ExploreGraphResponse {
  id_hex: string;
  label: string;
  hops: number;
  fanout: number;
  nodes: {
    id_hex: string;
    label: string;
    hop: number;
    tier?: number | null;
    belief_x?: number | null;
    belief_y?: number | null;
    belief_z?: number | null;
  }[];
  edges: {
    source_id_hex: string;
    target_id_hex: string;
    type: string;
    kind: 'path' | 'attestation' | 'consensus';
    ordinal?: number | null;
    run_length?: number | null;
    said?: number | null;
    matches?: number | null;
    claim_id_hex?: string | null;
    predicate_id_hex?: string | null;
    eff_mu: number;
    witnesses: number;
    hop: number;
    complete_weight?: number;
    refuted?: boolean;
    rating?: number;
    rd?: number;
    volatility?: number;
  }[];
  truncated?: boolean;
  max_nodes?: number;
  families?: GraphEdgeFamily[] | null;
  min_tier?: number | null;
  max_tier?: number | null;
  min_witnesses?: number | null;
}

export interface ExploreScanMetadata {
  full: boolean;
  consensus_limit?: number | null;
  evidence_limit?: number | null;
  hops: number;
  fanout: number;
  max_nodes?: number | null;
  consensus_out_truncated: boolean;
  consensus_in_truncated: boolean;
  evidence_truncated: boolean;
  graph_truncated: boolean;
  members_truncated?: boolean | null;
  peers_truncated?: boolean | null;
  members_limit?: number | null;
  peers_limit?: number | null;
  members_loaded?: number | null;
  peers_loaded?: number | null;
  peer_scope?: string | null;
}

export interface ExploreEntityResponse {
  id_hex: string;
  label: string;
  tier?: number | null;
  type?: string | null;
  exists: boolean;
  evidence_count: number;
  physicalities: ExplorePhysicalityRow[];
  salient_facts: SalientFactRow[];
  consensus_out: ExploreConsensusRow[];
  consensus_in: ExploreConsensusRow[];
  senses: ExploreSenseRow[];
  constituents: ExploreConstituentRow[];
  packed_vertices: ExplorePackedVertexRow[];
  realized_vertices: ExploreRealizedVertexRow[];
  evidence: LabeledEvidenceItem[];
  lexicon?: ResponseField | null;
  category?: string | null;
  highway_list?: string | null;
  highway_say?: string | null;
  banks?: Record<string, string> | null;
  hilbert?: string | null;
  entity_mask?: number | null;
  path_mask?: string | null;
  statement?: ExploreStatementView | null;
  graph?: ExploreGraphResponse | null;
  scan?: ExploreScanMetadata | null;
}

export interface ExploreAdjacencyRow {
  direction: string;
  peer_id_hex: string;
  peer_label: string;
  occurrences: number;
  paths: number;
}

export interface ExploreAdjacencyResponse {
  id_hex: string;
  items: ExploreAdjacencyRow[];
  offset: number;
  precedes_more: boolean;
  follows_more: boolean;
}

export interface ExploreCooccurrenceRow {
  peer_id_hex: string;
  peer_label: string;
  co_paths: number;
  salience: number;
}

export interface ExploreCooccurrenceResponse {
  id_hex: string;
  items: ExploreCooccurrenceRow[];
  offset: number;
  has_more: boolean;
}

export interface ExploreHighwayDivisionSummary {
  division: string;
  description: string;
  bank_name?: string | null;
  slot_count: number;
}

export interface ExploreHighwayMemberRow {
  entity_id_hex: string;
  entity_label: string;
  present: boolean;
  claim_count: number;
}

export interface ExploreHighwayResponse {
  object: string;
  division?: string | null;
  description?: string | null;
  slot_count: number;
  offset: number;
  limit: number;
  divisions: ExploreHighwayDivisionSummary[];
  members: ExploreHighwayMemberRow[];
}
export interface BillingReceipt {
  quote_id: string;
  amount_cents: number;
  currency: string;
  tenant: string;
  service_id: string;
}
export interface ExploreEntityDetailResponse {
  id: string;
  object: string;
  created: number;
  entity: ExploreEntityResponse;
  billing?: BillingReceipt | null;
}
export interface ExplorePeer {
  peer: string;
  kind: string;
  strength: number | null;
  peer_id_hex?: string | null;
  relation_id_hex?: string | null;
  route?: number | null;
}

export interface ExploreTrainingExportDetailResponse {
  id: string;
  export: {
    id_hex: string;
    label: string;
    generated_at: number;
    witness_rows: number;
    consensus_rows: number;
    entity: ExploreEntityResponse;
    members: { member_id_hex: string; member_label: string; kind: string; eff_mu: number; witnesses: number; }[];
    peers: ExplorePeer[];
    graph?: ExploreGraphResponse | null;
    scan?: ExploreScanMetadata | null;
  };
  billing?: BillingReceipt | null;
}

export interface UnicodeCloudResponse { count:number; perfcache_receipt_hex:string; positions_format:string; positions_bytes:number; }
export interface UnicodePointResponse { codepoint:number; display:string; id_hex:string; uca_order:number; x:number; y:number; z:number; m:number; radius:number; hilbert_hex:string; flags:number; }
