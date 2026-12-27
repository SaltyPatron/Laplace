export interface QueryShape {
  shape: string;
  summary: string;
  needs_topic2: boolean;
  needs_type: boolean;
  accepts_lang: boolean;
}

export interface RelationBand {
  band: number;
  name: string;
  rank: number;
  relation_types: number;
  consensus_rows: number;
}

export interface HighwayPopulationStatus {
  registry_ready: boolean;
  historical_population_complete?: boolean | null;
  has_matching_mask?: boolean | null;
  completed_at?: string | null;
  pending_pairs?: number | null;
  pending_refreshes?: number | null;
}

export interface QueryRow {
  reply: string;
  eff_mu?: number | null;
  witnesses?: number | null;
}

export interface QueryResult {
  object: string;
  shape: string;
  topic_id?: string | null;
  topic_label?: string | null;
  topic2_id?: string | null;
  topic2_label?: string | null;
  bands?: number[] | null;
  rows: QueryRow[];
}

/** Every dial the substrate accepts for a read. */
export interface QueryDials {
  depth: number;
  breadth: number;
  limit: number;
  steps: number;
  spread: number;
  max_stride: number;
  seed: string;
  directed: boolean;
  use_geometry: boolean;
}

// PostgreSQL integer and the managed QueryRequest counts use signed Int32.
export const QUERY_COUNT_MAX = 2 ** 31 - 1;
export const DIAL_DEFAULTS: QueryDials = {
  depth: 4,
  breadth: 5,
  limit: 40,
  steps: 24,
  spread: 0.7,
  max_stride: 5,
  seed: '',
  directed: false,
  use_geometry: false,
};

/** Which dials each shape reads; the dial panel shows only these. */
export const SHAPE_DIALS: Record<string, (keyof QueryDials)[]> = {
  band_facts: ['limit'],
  beam: ['depth', 'breadth', 'limit'],
  path: ['depth', 'directed', 'use_geometry'],
  neighbors: ['limit'],
  generate: ['steps', 'max_stride', 'spread', 'breadth', 'seed'],
  reason: ['depth', 'breadth', 'limit'],
  is_a: ['depth', 'breadth', 'limit'],
  what_is: ['depth', 'breadth', 'limit'],
  define: ['limit'],
  describe: ['limit'],
  related: ['limit'],
  walk: ['depth', 'breadth', 'limit'],
  complete: ['limit'],
};

export interface LeaderRow {
  subject_id: string;
  subject: string;
  relation: string;
  object_id: string;
  object: string;
  eff_mu: number;
  witnesses: number;
}

export interface ClaimLeaderRow {
  claim_id: string;
  parts: { id: string; label: string | null; run: number }[];
  confidence: number;
  witnesses: number;
  trajectory: string;
}

export interface BandLeaders {
  band: number;
  name: string;
  rows: LeaderRow[];
  claims?: ClaimLeaderRow[];
}

export interface EntityRecord {
  id: string;
  confirmed: number;
  contested: number;
  refuted: number;
  thin: number;
}

export interface TapeRow {
  holder: 'both' | 'x-only' | 'y-only' | string;
  type: string;
  fact: string;
  eff_mu?: number | null;
}

export interface MatchupSide {
  id: string;
  label: string;
  record: EntityRecord;
  top_facts: { type: string; fact: string; eff_mu: number; witnesses: number }[];
  readings?: {
    entity_id: string;
    definition_id: string;
    definition: string;
    eff_mu: number;
    witnesses: number;
    paths: { claim_id: string; relation: string; entity_id: string; label: string }[][];
  }[] | null;
}

export interface Matchup {
  x: MatchupSide;
  y: MatchupSide;
  tape: TapeRow[];
}

export interface ResponseFieldEntry {
  round: number;
  occurrence: number;
  anchor_id: string | null;
  anchor: string | null;
  entity_id: string;
  label: string;
  route: 'relation' | 'containment' | 'shape';
  claim_id: string | null;
  relation_id: string | null;
  relation: string | null;
  rating: number | null;
  deviation: number | null;
  volatility: number | null;
  usage: number | null;
  witnesses: number | null;
  distance: number | null;
  outbound: boolean | null;
}

export interface ResponseField {
  object: 'response.field' | 'lexicon';
  rounds: number;
  fanout: number;
  nearest: number;
  rows: ResponseFieldEntry[];
  readings?: LexiconReading[];
  connections?: { relation: string; claim_id: string; from: string; to: string; witnesses: number | null; from_id?: string | null; to_id?: string | null }[];
  shared_references?: ResponseField['connections'];
}

export interface ExploreSpiderRow {
  witness_id_hex: string;
  witness_label: string;
  trust: number;
  games: number;
  score: number;
  lineage_id_hex?: string | null;
  position?: number | null;
}

export interface LexiconReading {
  subject_upos?: string[] | null;
  target_id?: string | null;
  claim_id?: string | null;
  side: number;
  text: string;
  relation: string;
  via: string;
  claim_ids: string[];
  witnesses: number | null;
  standing: number;
  anchor_id?: string | null;
  spiders?: ExploreSpiderRow[] | null;
}

export interface MatchupVerdict {
  relation?: string | null;
  plane?: string | null;
  eff_mu?: number | null;
  usage?: number | null;
  geodesic?: number | null;
  verdict?: string | null;
}
