import { apiGet, apiPost, type ApiOptions } from '../api/client';

export interface IngestStartRequest {
  source: string;
  path?: string;
  arguments?: string[];
}

export interface IngestProcessReceipt {
  pid: number;
  process_run_id?: string;
  trace_id?: string | null;
  source: string;
  path: string | null;
  cli: string;
  arguments: string[];
  started_at: string;
  stdout?: string;
  stderr?: string;
}

export interface IngestCompletedReceipt {
  pid: number;
  process_run_id?: string;
  source: string;
  path?: string | null;
  cli?: string;
  arguments?: string[];
  started_at: string;
  ended_at: string;
  status: string;
  exit_code: number | null;
  output_incomplete: boolean;
  stdout?: string;
  stderr?: string;
}

export interface IngestSourceEntry {
  kind: 'recipe_source' | 'direct_lane';
  order?: number;
  name: string;
  category?: string;
  foundation?: boolean;
  opt_in?: boolean;
  witness: string | null;
  witness_id: string | null;
  staged_on_disk: boolean;
  stage_status: string;
  matched_path: string | null;
  trust_class: string | null;
  after: string[];
  recipes_count: number;
  data_set?: string | null;
  fetchable?: boolean;
  fetch_kind?: string | null;
  admitted_attestations?: number | null;
  registration_count?: number | null;
  sub_witness_count?: number | null;
  registered_witness_ids?: string[];
  last_run_id?: string | null;
  last_run_status?: string | null;
  last_run_at?: string | null;
}

export interface IngestCategorySummary {
  id: string;
  label: string;
  description: string;
  virtual: boolean;
  opt_in: boolean;
  source_count: number;
  staged_count: number;
  admitted_count: number;
  sources: string[];
}

export interface IngestSourcesList {
  sources: string[];
  entries?: IngestSourceEntry[];
  direct_inputs?: IngestSourceEntry[];
  registration_issue?: string | null;
  categories?: IngestCategorySummary[];
  data_dir?: string | null;
  recipes_dir?: string | null;
  scope: string;
  host: string;
  cliAvailable: boolean;
}

export interface IngestPlanResult {
  object: string;
  source: string;
  ok: boolean;
  exit_code: number | null;
  timed_out: boolean;
  elapsed_ms: number;
  cli: string;
  arguments: string[];
  stdout: string;
  stderr: string;
  output_incomplete: boolean;
}

export interface IngestStartReceipt extends IngestProcessReceipt {
  object: 'ingest.process';
  status: 'started';
  note: string;
}

export interface IngestProcessList {
  object: 'list';
  data: IngestProcessReceipt[];
  completed?: IngestCompletedReceipt[];
}

export interface IngestStopReceipt {
  object: 'ingest.process.stop';
  pid: number;
  found: boolean;
  was_running: boolean;
  stop_requested: boolean;
  note: string;
}

export function listIngestSources(opts: ApiOptions = {}) {
  return apiGet<IngestSourcesList>('/v1/admin/ingest/sources', opts);
}

export function planIngestSource(source: string, opts: ApiOptions = {}) {
  return apiPost<IngestPlanResult>('/v1/admin/ingest/plan', { source }, opts);
}

export function listIngestProcesses(opts: ApiOptions = {}) {
  return apiGet<IngestProcessList>('/v1/admin/ingest/processes', opts);
}

export function startIngest(request: IngestStartRequest, opts: ApiOptions = {}) {
  return apiPost<IngestStartReceipt>('/v1/admin/ingest/start', request, opts);
}

export interface IngestCategoryStartReceipt extends IngestStartReceipt {
  category: string;
  sources: string[];
}

export function startCategoryIngest(category: string, opts: ApiOptions = {}) {
  return apiPost<IngestCategoryStartReceipt>('/v1/admin/ingest/category', { category }, opts);
}

export interface WikidataCartridge {
  id: string;
  description: string;
  emit_formulas: boolean;
  emit_fide_links?: boolean;
  include_all_properties: boolean;
  closure_hops: number;
  property_selectors: string[];
  class_selectors: string[];
  sparql_selectors?: string[];
  seed_ids: string[];
  staged_on_disk: boolean;
  staged_path: string | null;
  staged_files: number;
  ingest_source: string;
}

export interface WikidataCartridgesList {
  object: string;
  catalog_path: string | null;
  extractor_available: boolean;
  data_dir: string | null;
  dump_present: boolean;
  dump_path: string | null;
  cartridges: WikidataCartridge[];
}

export interface WikidataExtractRequest {
  cartridge?: string;
  qids?: string[];
  source_name?: string;
  start_ingest?: boolean;
}

export interface WikidataExtractResult {
  object: string;
  ok: boolean;
  status?: string;
  pid?: number;
  process_run_id?: string;
  started_at?: string;
  exit_code?: number;
  elapsed_ms?: number;
  cartridge: string | null;
  qids: string[];
  output_dir: string;
  mode: string;
  start_ingest?: boolean;
  note?: string;
  stdout?: string;
  stderr?: string;
  ingest?: { pid: number; process_run_id: string; source: string; path: string | null } | null;
}

export interface IngestFetchReceipt {
  object: 'ingest.fetch';
  pid: number;
  process_run_id: string;
  source: string;
  dataset: string;
  kind: string;
  data_dir: string;
  start_ingest: boolean;
  started_at: string;
  status: string;
  note: string;
}

export function fetchIngestSource(request: { source: string; start_ingest?: boolean }, opts: ApiOptions = {}) {
  return apiPost<IngestFetchReceipt>('/v1/admin/ingest/fetch', request, opts);
}

export function stopIngest(pid: number, opts: ApiOptions = {}) {
  return apiPost<IngestStopReceipt>('/v1/admin/ingest/stop', { pid }, opts);
}

export function listWikidataCartridges(opts: ApiOptions = {}) {
  return apiGet<WikidataCartridgesList>('/v1/admin/ingest/wikidata/cartridges', opts);
}

export function extractWikidataCartridge(request: WikidataExtractRequest, opts: ApiOptions = {}) {
  return apiPost<WikidataExtractResult>('/v1/admin/ingest/wikidata/extract', request, opts);
}
