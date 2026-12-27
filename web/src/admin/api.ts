import { apiGet, apiPost, apiPutText, type ApiOptions } from '../api/client';

/** One row of `ops.api()` — the installed-operation allow-list. */
export interface OpSignature {
  name: string;
  args: string;
  returns: string;
  /**
   * `procedure` is CALLed and returns no rows; `function` is SELECTed. The
   * endpoint switches on this, and so must anything that renders a result.
   */
  kind?: string;
}

/**
 * Which operations may write, and which destroy testimony — from the server's
 * own lists (`InstalledOpInvoker.WritableOps` / `DestructiveOps`), never guessed
 * from the operation's name.
 */
export interface OpPolicy {
  object: string;
  writable: string[];
  destructive: string[];
}

export function opPolicy(opts: ApiOptions = {}) {
  return apiGet<OpPolicy>('/v1/admin/ops/policy', opts);
}

/** Recipe receipt from the application journal. Older receipts have no recorded substrate generation. */
export interface IngestRun {
  substrate_generation?: string | null;
  run_id: string;
  parent_run_id?: string | null;
  run_kind?: string | null;
  target_label?: string | null;
  trace_id?: string | null;
  host?: string | null;
  pid?: number | null;
  source_name: string;
  source_id: string | null;
  layer: number | null;
  status: string;
  phase: string | null;
  started_at: string | null;
  ended_at: string | null;
  units_attempted: number | null;
  units_applied: number | null;
  units_failed: number | null;
  entities: number | null;
  physicalities: number | null;
  attestations: number | null;
  attestations_measured?: boolean;
  records_done?: number | null;
  claims_staged?: number | null;
  compositions_total?: number | null;
  compositions_reused?: number | null;
  presence_rounds?: number | null;
  presence_calls?: number | null;
  presence_ids?: number | null;
  cached_roots?: number | null;
  decompose_ms?: number | null;
  verify_ms?: number | null;
  dedup_ms?: number | null;
  copy_ms?: number | null;
  publish_ms?: number | null;
  gin_ms?: number | null;
  decompose_mb_per_s?: number | null;
  load_rows_per_s?: number | null;
  file_counters_measured?: boolean;
  files_done: number | null;
  files_total: number | null;
  input_units_done: number | null;
  input_units_total: number | null;
  fold_drain_ms: number | null;
  writer_maintenance_ms: number | null;
  throughput_rows: number | null;
  throughput_elapsed_ms: number | null;
  throughput_rows_per_s: number | null;
  throughput_baseline_rows_per_s: number | null;
  throughput_slowdown_ratio: number | null;
  throughput_compared: boolean | null;
  throughput_status: string | null;
  evidence_persisted: boolean | null;
  error: string | null;
}

export interface IngestRunEvent {
  event_id: number;
  event_id_text?: string;
  run_id: string;
  occurred_at: string;
  level: 'info' | 'warning' | 'error' | string;
  phase: string | null;
  event_kind: string;
  source_name: string | null;
  file_label: string | null;
  message: string;
  details: Record<string, unknown> | null;
}

/** One independently scheduled file inside an ingest run. */
export interface IngestFile {
  run_id: string;
  file_label: string;
  source_name: string;
  file_id: string | null;
  status: string;
  started_at: string | null;
  ended_at: string | null;
  bytes: number | null;
  records: number | null;
  entities: number | null;
  physicalities: number | null;
  attestations: number | null;
  error: string | null;
}

export interface OpResult<T> {
  object: string;
  name: string;
  rows: T[];
  truncated_at?: number | null;
}

/**
 * Call an installed substrate operation by name.
 *
 * `POST /v1/op` resolves the name against `ops.api()` and refuses anything
 * outside it, so this is a named call and never SQL text. The endpoint binds a
 * read-only data source (SubstrateClient.InvokeOpAsync) for every op except
 * those on the write allow-list (InstalledOpInvoker.WritableOps), which get a
 * writable connection. Every other catalog write fails read-only.
 */
export function callOp<T = Record<string, unknown>>(
  name: string,
  args?: Record<string, unknown>,
  maxRows = 200,
  timeoutSeconds?: number,
  opts: ApiOptions = {},
) {
  return apiPost<OpResult<T>>(
    '/v1/op',
    {
      name,
      ...(args && Object.keys(args).length ? { args } : {}),
      max_rows: maxRows,
      ...(timeoutSeconds ? { timeout_seconds: timeoutSeconds } : {}),
    },
    opts,
  );
}

/** The installed-operation catalog, optionally filtered by substring. */
export function listOps(like?: string, opts: ApiOptions = {}) {
  return callOp<OpSignature>('ops.api', like ? { p_like: like } : undefined, 2000, undefined, opts);
}

/** Committed runs from the application journal for the selected substrate. */
export function ingestRuns(
  limit: number | 'all' = 25,
  opts: ApiOptions = {},
  sourceId = '',
  linked = false,
  extra?: { kind?: string; parentRunId?: string; includeUnmapped?: boolean },
) {
  const query = journalPage(limit, linked);
  if (sourceId) query.set('source_id', sourceId);
  if (extra?.kind) query.set('kind', extra.kind);
  if (extra?.parentRunId) query.set('parent_run_id', extra.parentRunId);
  if (extra?.includeUnmapped) query.set('include_unmapped', 'true');
  return apiGet<OpResult<IngestRun>>(`/v1/admin/ingest/runs?${query}`, opts);
}

/** Structured phase/window/diagnostic events for one run from app.ingest_run_events. */
export type EventWindow = { after: string } | { before: string } | 'latest' | 'first';
export function ingestEvents(runId: string, limit = 250, opts: ApiOptions = {}, level = '', window: EventWindow = 'first') {
  const query = new URLSearchParams({ limit: String(limit) });
  if (level) query.set('level', level);
  if (window === 'latest') query.set('latest', 'true');
  else if (window !== 'first') {
    if ('before' in window) query.set('before', window.before);
    else query.set('after', window.after);
  }
  return apiGet<OpResult<IngestRunEvent> & { before: string | null; after: string | null }>(
    `/v1/admin/ingest/runs/${encodeURIComponent(runId)}/events?${query}`,
    opts,
  );
}

/** Prune non-catalog / orphaned test receipts while keeping canonical corpus runs. */
export function pruneUnmappedIngestRuns(opts: ApiOptions = {}) {
  return apiPost<OpResult<Record<string, unknown>>>('/v1/admin/ingest/runs/prune-unmapped', {}, opts);
}

function journalPage(limit: number | 'all', linked: boolean) {
  const query = new URLSearchParams();
  if (limit === 'all') query.set('all', 'true');
  else query.set('limit', String(limit));
  if (linked) query.set('linked', 'true');
  return query;
}

/** Per-file work for one run, with active and failed files sorted first. */
export function ingestFiles(runId: string, limit: number | 'all' = 200, opts: ApiOptions = {}, linked = false, failures = false) {
  const query = journalPage(limit, linked);
  if (failures) query.set('failures', 'true');
  return apiGet<OpResult<IngestFile>>(
    `/v1/admin/ingest/runs/${encodeURIComponent(runId)}/files?${query}`,
    opts,
  );
}

/** Force an orphaned or active run receipt closed in the application journal. */
export function closeIngestRun(runId: string, status = 'cancelled', opts: ApiOptions = {}) {
  return apiPost<OpResult<Record<string, unknown>>>(
    `/v1/admin/ingest/runs/${encodeURIComponent(runId)}/close`,
    { status },
    opts,
  );
}

/** Clear terminal run receipts from app.ingest_runs and purge any stale ephemeral stream files. */
export function clearIngestRuns(opts: ApiOptions = {}) {
  return apiPost<OpResult<Record<string, unknown>>>('/v1/admin/ingest/runs/clear', {}, opts);
}

// ---------------------------------------------------------------------------
// Activity and cancellation
// ---------------------------------------------------------------------------

/** One backend on this database, from `ops.activity()`. */
export interface ActivityRow {
  pid: number;
  is_self: boolean;
  /**
   * Postgres masked state/query because the role lacks pg_read_all_stats. A
   * different fact from an idle session, which still reports state='idle'.
   */
  restricted: boolean;
  usename: string | null;
  application_name: string | null;
  client_addr: string | null;
  backend_type: string | null;
  state: string | null;
  wait_event_type: string | null;
  wait_event: string | null;
  query_seconds: number | null;
  xact_seconds: number | null;
  backend_seconds: number | null;
  query: string | null;
}

export interface SignalResult {
  pid: number;
  signalled: boolean;
  was_state: string | null;
  was_query: string | null;
  was_seconds: number | null;
}

export function activity(minSeconds = 0, includeIdle = true, opts: ApiOptions = {}, limit = 500) {
  return callOp<ActivityRow>(
    'ops.activity',
    { p_min_seconds: minSeconds, p_include_idle: includeIdle },
    limit,
    undefined,
    opts,
  );
}

/** End the running statement; the session survives and rolls back cleanly. */
export function cancelBackend(pid: number, opts: ApiOptions = {}) {
  return callOp<SignalResult>('ops.cancel_backend', { p_pid: pid }, 1, undefined, opts);
}

/** Drop the connection — the escalation for a backend that ignored a cancel. */
export function terminateBackend(pid: number, opts: ApiOptions = {}) {
  return callOp<SignalResult>('ops.terminate_backend', { p_pid: pid }, 1, undefined, opts);
}

// ---------------------------------------------------------------------------
// Repair
// ---------------------------------------------------------------------------

export interface IndexHealthRow {
  index_name: string;
  table_name: string;
  schema_name: string;
  valid: boolean;
  is_partitioned_parent: boolean;
  leaf_count: number;
}

/** Empty set = healthy. leaf_count 0 on a partitioned parent is the shell class. */
export function indexHealth(opts: ApiOptions = {}) {
  return callOp<IndexHealthRow>('ops.index_health', undefined, 500, undefined, opts);
}

/**
 * Rebuild every invalid index, one COMMIT each. Long — the caller passes a
 * generous timeout and cancels from the Activity tab if it must stop.
 */
export function reindexInvalid(dryRun: boolean, timeoutSeconds = 3600, opts: ApiOptions = {}) {
  return callOp<Record<string, unknown>>(
    'ops.reindex_invalid', { p_dry_run: dryRun }, 1, timeoutSeconds, opts);
}

export function analyzeSubstrate(timeoutSeconds = 3600, opts: ApiOptions = {}) {
  return callOp<Record<string, unknown>>(
    'ops.analyze_substrate', undefined, 1, timeoutSeconds, opts);
}

export interface VacuumResult {
  object: string;
  statement: string;
  elapsed_ms: number;
}

/**
 * VACUUM is not an installed operation and cannot be: Postgres refuses it inside
 * a transaction block, and a procedure body is always in one. The endpoint issues
 * it on its own autocommit connection.
 */
export function vacuum(
  body: { table?: string; full?: boolean; analyze?: boolean; timeout_seconds?: number },
  opts: ApiOptions = {},
) {
  return apiPost<VacuumResult>('/v1/admin/maintenance/vacuum', body, opts);
}

// ---------------------------------------------------------------------------
// Data retraction
// ---------------------------------------------------------------------------

export interface SourceRosterRow {
  source: string;
  source_id: string;
  known: boolean;
  ingested: boolean;
  evidence_approx: number;
  has_entities: boolean;
  last_run_status: string | null;
  last_run_at: string | null;
  throughput_status: string | null;
  throughput_compared: boolean;
  throughput_rows_per_s: number | null;
  throughput_baseline_rows_per_s: number | null;
  throughput_slowdown_ratio: number | null;
  [k: string]: unknown;
}

export function sourceStatus(opts: ApiOptions = {}) {
  return callOp<SourceRosterRow>('ops.source_status', undefined, 500, undefined, opts);
}

/**
 * Lawful retraction of one source's testimony: delete its evidence, refold every
 * touched cell from what survives, cull cells left with zero witnesses, and drain
 * the mask-repair queue. Irreversible: the testimony returns only by re-ingesting
 * that source.
 */
export function evictSource(
  sourceIdHex: string,
  timeoutSeconds = 21600,
  opts: ApiOptions = {},
) {
  return callOp<Record<string, unknown>>(
    'ops.evict_source', { p_source: sourceIdHex }, 1, timeoutSeconds, opts);
}

// ---------------------------------------------------------------------------
// External agent routing
// ---------------------------------------------------------------------------

export interface AgentRoute {
  name: string;
  provider: string;
  model: string | null;
  base_url: string;
  /** The VARIABLE NAME a key is read from — never a key value. */
  key_env: string;
  credential_source: string;
  auth: string;
  credentialed: boolean;
  alias: boolean;
  default: boolean;
}

export interface AgentRoutes {
  object: string;
  config: string | null;
  searched: string[];
  default: string | null;
  secret_file: string;
  rows: AgentRoute[];
}

export function agentRoutes(opts: ApiOptions = {}) {
  return apiGet<AgentRoutes>('/v1/admin/agents', opts);
}

export interface AgentConfigFile {
  object: string;
  path: string | null;
  exists: boolean;
  write_path: string | null;
  content: string | null;
}

export function agentConfig(opts: ApiOptions = {}) {
  return apiGet<AgentConfigFile>('/v1/admin/agents/config', opts);
}

export interface AgentConfigSaved {
  path: string;
  written: boolean;
  routes: number;
}

/**
 * Parsed server-side by the same parser every `ask` uses before it is written; an
 * invalid document is refused, not saved.
 */
export function saveAgentConfig(content: string, opts: ApiOptions = {}) {
  return apiPutText<AgentConfigSaved>('/v1/admin/agents/config', content, opts);
}

export interface AgentReply {
  object: string;
  agent: string;
  provider: string;
  model: string;
  reply: string;
  finish_reason: string | null;
  input_tokens: number | null;
  output_tokens: number | null;
  attempts: number;
  provider_ms: number;
  note: string | null;
}

/** Prove a route end to end with the same client the MCP `ask` tool uses. */
export interface AgentReview {
  provider:string;model:string;destination:string;workspace:string;review_id:string;max_tokens:number|null;has_system:boolean;
}
export function reviewAgent(body:{prompt:string;model?:string;timeout_seconds:number},opts:ApiOptions){
  return apiPost<AgentReview>('/v1/admin/agents/ask',{...body,review:true},opts);
}

export function askAgent(
  body: { prompt: string; model?: string; provider?: string; system?: string; timeout_seconds?: number; expected_review?:string },
  opts: ApiOptions = {},
) {
  return apiPost<AgentReply>('/v1/admin/agents/ask', body, opts);
}
