import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Modal, Muted, Panel, ReadStatus, Toggle, useReadResource, Select } from '@ui';
import { ResultWorkspace, type ResultColumn } from '../ui/composites/ResultWorkspace/ResultWorkspace';
import { captureRows } from '../ui/lib/resultRows';
import { useAppStore } from '../store';
import { clearIngestRuns, closeIngestRun, ingestEvents, ingestFiles, ingestRuns, pruneUnmappedIngestRuns, type IngestFile, type IngestRun, type IngestRunEvent, type EventWindow } from './api';
import { IngestRunFailure } from './IngestRunFailure';
import { countText, ingestDuration, ingestStatusTone, OPEN_INGEST_STATES, progressText } from './ingestPresentation';
import styles from './Admin.module.css';

const REFRESH_MS = 3000;

function formatBytes(bytes: number | null): string {
  if (bytes == null) return '—';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MiB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GiB`;
}

function Status({ value }: { value: string | null }) {
  return value
    ? <span className={`${styles.badge} ${styles[ingestStatusTone(value)]}`}>{value}</span>
    : <span>Not recorded</span>;
}

function progress(done: number | null, total: number | null) {
  if (done == null || total == null || done < 0 || total <= 0 || done > total) return null;
  // Only the exact final count can display 100%.
  const percentage = done === total ? '100%' : done > 0 && done / total < 0.001
    ? '<0.1%' : `${Math.floor(done / total * 1000) / 10}%`;
  return { done, total, percentage };
}

function RunProgress({ run }: { run: IngestRun }) {
  const bytes = progress(run.input_units_done, run.input_units_total);
  const files = run.file_counters_measured === true ? progress(run.files_done, run.files_total) : null;
  const current = bytes ?? files;
  const active = OPEN_INGEST_STATES.has(run.status.toLowerCase());
  const elapsed = run.throughput_elapsed_ms;
  const rate = elapsed && elapsed > 0 && run.input_units_done ? run.input_units_done * 1000 / elapsed : null;
  const fileText = run.file_counters_measured !== true || run.files_done == null
    ? null : files ? progressText(files.done, files.total) : countText(run.files_done);
  const byteText = bytes ? `${formatBytes(bytes.done)} / ${formatBytes(bytes.total)}`
    : run.input_units_done == null ? null : `${formatBytes(run.input_units_done)} read`;
  return (
    <div className={styles.runProgress}>
      {active && run.phase === 'retiring-prior-witness' ? (
        <strong>Published · removing earlier witness</strong>
      ) : active && current && current.done === current.total && (
        <strong>{run.phase === 'source-publication' ? 'Publishing claims and standings' : 'Input read'}</strong>
      )}
      <div className={styles.progressHeading}>
        <strong>{bytes ? byteText : files ? `Files ${fileText}` : byteText ?? (active ? 'Waiting for counts' : 'No byte count')}</strong>
        {current && <span>{current.percentage}</span>}
      </div>
      {current
        ? <progress className={styles.progressBar} max={current.total} value={current.done} aria-label={bytes ? 'Byte progress' : 'File progress'} />
        : active && <progress className={styles.progressBar} aria-label="Ingestion in progress" />}
      {rate != null && <span className={styles.progressPct}>{formatBytes(rate)}/s average input</span>}
      {files && !bytes && byteText && <span className={styles.progressPct}>{byteText}</span>}
      {(bytes || !files) && fileText && <span className={styles.progressPct}>Files {fileText}</span>}
    </div>
  );
}

export function IngestJournal({ refreshSignal = 0, canManage = false }: { refreshSignal?: number; canManage?: boolean }) {
  const { tenant, authUser } = useAppStore();
  return <RunWorkspace key={JSON.stringify([tenant, authUser?.id])} tenant={tenant} refreshSignal={refreshSignal} canManage={canManage} />;
}

function RunWorkspace({ tenant, refreshSignal, canManage }: { tenant: string; refreshSignal: number; canManage: boolean }) {
  const [params, setParams] = useSearchParams();
  const [live, setLive] = useState(true);
  const [limit, setLimit] = useState<number | 'all'>(() => params.has('source_id') ? 'all' : 25);
  const [kind, setKind] = useState<'recipe' | 'direct' | 'all'>('recipe');
  const [includeUnmapped, setIncludeUnmapped] = useState(false);
  const linked = params.get('linked') === 'true';
  const [confirming, setConfirming] = useState<IngestRun | null>(null);
  const [confirmClear, setConfirmClear] = useState(false);
  const [closing, setClosing] = useState(false);
  const [clearing, setClearing] = useState(false);
  const [pruning, setPruning] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const closingRef = useRef(false);
  const expandedRun = params.get('run');
  const filter = params.get('source') ?? '';
  const sourceId = params.get('source_id')?.toLowerCase() || '';
  const valid = (id?: string | null) => !!id && /^[0-9a-f]{32}$/i.test(id);

  const heading = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (sourceId && !expandedRun) heading.current?.focus();
  }, [sourceId, expandedRun]);

  const runsRead = useReadResource({
    key: JSON.stringify(['ingest-runs', tenant, limit, sourceId, linked, kind, includeUnmapped]),
    refreshMs: live && limit !== 'all' ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestRuns(limit, { tenant, signal }, sourceId, linked, { kind, includeUnmapped });
      return { ...captureRows(
        result.rows,
        result.truncated_at != null ? `Showing ${result.truncated_at} runs. Choose All for the complete list.` : 'All matching runs.',
        { operation: 'app.ingest_runs', requested_limit: limit },
      ), partial: result.truncated_at != null };
    },
  });

  useEffect(() => {
    if (refreshSignal > 0) void runsRead.refresh();
  }, [refreshSignal]);

  function setParam(name: string, value: string | null, replace = false) {
    const next = new URLSearchParams(params);
    if (name === 'linked') next.delete('run');
    if (value) next.set(name, value);
    else next.delete(name);
    setParams(next, { replace });
  }

  async function closeReceipt(run: IngestRun) {
    if (closingRef.current) return;
    closingRef.current = true;
    setClosing(true);
    setActionError(null);
    try {
      await closeIngestRun(run.run_id, 'cancelled', { tenant });
      setConfirming(null);
      await runsRead.refresh();
    } catch (failure) {
      setActionError(
        `${run.source_name}: ${failure instanceof Error ? failure.message : String(failure)}. ` +
        'The outcome may be unknown after a transport failure; refresh the receipt before trying again.',
      );
    } finally {
      closingRef.current = false;
      setClosing(false);
    }
  }

  async function clearHistory() {
    if (clearing) return;
    setClearing(true);
    setActionError(null);
    try {
      await clearIngestRuns({ tenant });
      setConfirmClear(false);
      setParam('run', null);
      await runsRead.refresh();
    } catch (failure) {
      setActionError(
        `Clear history failed: ${failure instanceof Error ? failure.message : String(failure)}.`,
      );
    } finally {
      setClearing(false);
    }
  }

  async function pruneUnmapped() {
    if (pruning) return;
    setPruning(true);
    setActionError(null);
    try {
      await pruneUnmappedIngestRuns({ tenant });
      await runsRead.refresh();
    } catch (failure) {
      setActionError(`Prune unmapped failed: ${failure instanceof Error ? failure.message : String(failure)}.`);
    } finally {
      setPruning(false);
    }
  }

  const columns: ResultColumn<IngestRun>[] = [
    {
      key: 'source_name',
      label: 'Run',
      render: (run) => (
        <div className={styles.runIdentity}>
          {valid(run.source_id)
            ? <Link className={styles.source} to={'/explore/source/' + run.source_id!.toLowerCase()}>{run.source_name}</Link>
            : <><strong>{run.source_name}</strong>
              {run.run_kind === 'campaign'
                ? <span className={styles.progressPct}>Campaign batch</span>
                : <Link to={'/explore/sources?sources=' + encodeURIComponent(run.source_name)}>Search by name</Link>}</>}
          {run.run_kind && run.run_kind !== 'recipe' && <span className={styles.badge}>{run.run_kind}</span>}
          {run.parent_run_id && <span className={styles.progressPct}>Campaign child</span>}
          {!run.substrate_generation && <span className={styles.progressPct}>Earlier receipt · witness present now</span>}
          <code className={styles.runId}>{run.source_id || 'Source ID unavailable'}</code>
          <code className={styles.runId} title={run.run_id}>{run.run_id}</code>
        </div>
      ),
    },
    {
      key: 'status',
      label: 'State',
      render: (run) => (
        <div className={styles.runState}>
          <Status value={run.status} />
          {run.phase && run.phase !== run.status && <strong>{run.phase}</strong>}
          {run.error && <IngestRunFailure run={run} tenant={tenant} />}
        </div>
      ),
    },
    { key: 'input_units_done', label: 'Progress', render: (run) => <RunProgress run={run} /> },
    {
      key: 'entities',
      label: 'Run counters',
      render: (run) => (
        <div className={styles.outputCounts}>
          <span><strong>{countText(run.entities)}</strong><small>entities reported</small></span>
          <span><strong>{countText(run.physicalities)}</strong><small>physicalities reported</small></span>
          <span><strong>{run.attestations_measured !== true ? 'Not measured' : countText(run.attestations)}</strong><small>attestations reported</small></span>
          {run.attestations_measured === true && run.entities === 0 && run.physicalities === 0 && run.attestations === 0 && <em>All reported counters are zero</em>}
        </div>
      ),
    },
    {
      key: 'throughput_status',
      label: 'Performance',
      render: (run) => (
        <div className={styles.runPerformance}>
          {run.decompose_mb_per_s != null && (
            <span><strong>Decompose:</strong> {run.decompose_mb_per_s.toFixed(1)} MB/s{run.decompose_ms != null ? ` (${(run.decompose_ms / 1000).toFixed(1)}s)` : ''}</span>
          )}
          {run.load_rows_per_s != null ? (
            <span><strong>DB Load:</strong> {countText(run.load_rows_per_s)} rows/s{run.copy_ms != null ? ` (${(run.copy_ms / 1000).toFixed(1)}s)` : ''}</span>
          ) : (
            <strong>{run.throughput_rows_per_s == null ? 'Rate not recorded' : `${countText(run.throughput_rows_per_s)} rows/s`}</strong>
          )}
          {run.gin_ms != null && run.gin_ms > 0 && <span className={styles.progressPct}>GIN drain {(run.gin_ms / 1000).toFixed(1)}s</span>}
          {(run.ended_at || OPEN_INGEST_STATES.has(run.status.toLowerCase())) && <span>{ingestDuration(run.started_at, run.ended_at)}</span>}
          <time className={styles.progressPct} dateTime={run.started_at ?? undefined}>
            {run.started_at ? new Date(run.started_at).toLocaleString() : 'Start not recorded'}
          </time>
        </div>
      ),
    },
    {
      key: 'ended_at',
      label: 'Actions',
      render: (run) => (
        <div className={styles.runActions}>
          <Button
            variant="ghost"
            aria-expanded={expandedRun === run.run_id}
            onClick={() => setParam('run', expandedRun === run.run_id ? null : run.run_id)}
          >
            {expandedRun === run.run_id ? 'Hide details' : 'Inspect run'}
          </Button>
          {OPEN_INGEST_STATES.has(run.status.toLowerCase()) && canManage
            ? (
              <Button
                variant="ghost"
                disabled={closing}
                onClick={() => { setConfirming(run); setActionError(null); }}
              >
                Close journal…
              </Button>
            )
            : <span className={styles.progressPct}>{run.ended_at ? `Ended ${new Date(run.ended_at).toLocaleString()}` : OPEN_INGEST_STATES.has(run.status.toLowerCase()) ? 'In progress' : 'End time unavailable'}</span>}
        </div>
      ),
    },
  ];

  const snapshot = runsRead.data;
  const open = snapshot?.rows.filter((run) => OPEN_INGEST_STATES.has(run.status.toLowerCase())).length;
  const selected = snapshot?.rows.find((run) => run.run_id === expandedRun);

  return (
    <>
      <Panel title="Ingestion runs" expandable>
        {sourceId && <div ref={heading} tabIndex={-1} role="group" aria-label="Source receipts">
          {valid(sourceId) ? <>Exact source ID <code>{sourceId}</code>
            {snapshot && <strong> · {snapshot.partial ? 'At least ' : ''}{snapshot.rows.length} matching {snapshot.rows.length === 1 ? 'run' : 'runs'} in scope</strong>}
          </> : 'Invalid source ID.'}
          {' '}<Button variant="ghost" onClick={() => setParam('source_id', null)}>Clear source ID</Button>
        </div>}
        <Muted>Recipe runs on the current substrate. Direct inputs and user turns are kept separate. <Link to="/explore/sources">Browse source registrations</Link></Muted>
        <div className={styles.toolbar}>
          <label className={styles.liveLabel}>
            <Toggle checked={live} onCheckedChange={setLive} aria-label="Live refresh" />
            Live · {REFRESH_MS / 1000}s
          </label>
          <label className={styles.liveLabel}>
            <Toggle checked={linked} onCheckedChange={(value) => setParam('linked', value ? 'true' : null)} aria-label="Include earlier receipts for present witnesses" />
            Include earlier receipts for present witnesses
          </label>
          <label className={styles.limitLabel}>
            Scope
            <Select className={styles.limitSelect} value={kind} onChange={(event) => setKind(event.target.value as 'recipe' | 'direct' | 'all')}>
              <option value="recipe">Corpus &amp; campaigns</option>
              <option value="direct">Direct &amp; witness</option>
              <option value="all">All runs</option>
            </Select>
          </label>
          <label className={styles.liveLabel}>
            <Toggle checked={includeUnmapped} onCheckedChange={setIncludeUnmapped} aria-label="Include unmapped/test runs" />
            Include unmapped/test
          </label>
          <label className={styles.limitLabel}>
            Runs
            <Select className={styles.limitSelect} value={limit} onChange={(event) => setLimit(event.target.value === 'all' ? 'all' : Number(event.target.value))}>
              <option value="all">All</option>
              {[10, 25, 50, 100, 500].map((value) => <option key={value} value={value}>{value}</option>)}
            </Select>
          </label>
          <Button variant="ghost" onClick={() => void runsRead.refresh()}>Refresh</Button>
          {canManage && (
            <Button variant="ghost" disabled={pruning} onClick={() => void pruneUnmapped()}>
              Prune unmapped
            </Button>
          )}
          {canManage && (runsRead.data?.rows.length ?? 0) > 0 && (
            <Button variant="ghost" disabled={clearing} onClick={() => { setConfirmClear(true); setActionError(null); }}>
              Clear history
            </Button>
          )}
        </div>
        <ReadStatus label="Ingestion runs" resource={runsRead} />
        {open != null && <Muted>{open} open among {snapshot?.rows.length ?? 0} received runs.</Muted>}
        {sourceId && snapshot?.rows.length === 0 && <p>No matching run for this source ID in the selected scope.</p>}
        {snapshot && (
          <ResultWorkspace
            scopeKey={JSON.stringify(['ingest-runs', tenant, sourceId])}
            label="Ingestion receipts"
            snapshot={snapshot}
            columns={columns}
            rowLabel={(run) => `${run.source_name} run ${run.run_id}`}
            filterText={filter}
            onFilterTextChange={(value) => setParam('source', value, true)}
            selectable={false}
            compact
          />
        )}
        <Muted>Progress measures input read. Publication can continue after the last file. Earlier receipts match a current witness ID, but their original database is unknown.</Muted>
      </Panel>

      {expandedRun && (
        <RunDetailDrawer
          key={JSON.stringify([tenant, expandedRun])}
          runId={expandedRun}
          tenant={tenant}
          live={live}
          linked={linked}
          run={selected}
          onSelectRun={(id) => setParam('run', id)}
          onClose={() => setParam('run', null)}
        />
      )}

      <Modal
        open={confirmClear}
        onClose={() => { if (!clearing) setConfirmClear(false); }}
        title="Clear ingestion run history?"
        actions={(
          <>
            <Button variant="ghost" disabled={clearing} onClick={() => setConfirmClear(false)}>Keep history</Button>
            <Button loading={clearing} onClick={() => void clearHistory()}>Clear terminal runs</Button>
          </>
        )}
      >
        <p>Removes terminal receipts and completed progress streams for this substrate. Active runs, earlier linked receipts and the substrate data are preserved.</p>
        {actionError && <ErrorText role="alert">{actionError}</ErrorText>}
      </Modal>

      <Modal
        open={confirming != null}
        onClose={() => { if (!closingRef.current) setConfirming(null); }}
        title="Close this journal receipt?"
        actions={(
          <>
            <Button variant="ghost" disabled={closing} onClick={() => setConfirming(null)}>Go back</Button>
            <Button loading={closing} onClick={() => confirming && void closeReceipt(confirming)}>Mark journal cancelled</Button>
          </>
        )}
      >
        <p>Source: {confirming?.source_name}. Run: <code>{confirming?.run_id}</code>.</p>
        <p>This changes the shared journal receipt only. It does not stop a CLI process or database backend. Use Activity to inspect and stop active backend work before closing its receipt.</p>
        <Link to="/operator?section=activity">Open Activity</Link>
        <details>
          <summary>Journal endpoint</summary>
          <pre className={styles.sig}>{confirming ? `POST /v1/admin/ingest/runs/${confirming.run_id}/close {"status":"cancelled"}` : ''}</pre>
        </details>
        {actionError && <ErrorText role="alert">{actionError}</ErrorText>}
      </Modal>
    </>
  );
}

function RunDetailDrawer({ runId, tenant, live, linked, run, onSelectRun, onClose }: {
  linked: boolean; runId: string; tenant: string; live: boolean; run?: IngestRun;
  onSelectRun: (id: string) => void; onClose: () => void;
}) {
  const isCampaign = run?.run_kind === 'campaign';
  const [tab, setTab] = useState<'overview' | 'campaign' | 'events' | 'files'>(isCampaign ? 'campaign' : 'events');
  const [limit, setLimit] = useState<number | 'all'>(250);
  const [eventLevel, setEventLevel] = useState('');
  const [eventWindow, setEventWindow] = useState<EventWindow>('latest');
  const eventScope = JSON.stringify(['ingest-events', tenant, runId, eventLevel, eventWindow]);
  const following = eventWindow === 'latest';
  const closed = !!run && !OPEN_INGEST_STATES.has(run.status.toLowerCase());
  const countersMeasured = run?.file_counters_measured === true;
  const valid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(runId) || /^[0-9a-f]{32}$/i.test(runId);

  const filesRead = useReadResource({
    key: JSON.stringify(['ingest-files', tenant, runId, limit, linked, closed]),
    enabled: valid && tab === 'files',
    refreshMs: live && !closed && limit !== 'all' ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestFiles(runId, limit, { tenant, signal }, linked);
      return captureRows(
        result.rows,
        result.truncated_at != null ? `Showing ${result.truncated_at} files, active and failed first. Choose All to see every receipt.` : 'All matching file receipts.',
        { operation: 'app.ingest_run_files', run_id: runId, requested_limit: limit },
      );
    },
  });

  const eventsRead = useReadResource({
    key: JSON.stringify([eventScope, closed]),
    enabled: valid && tab === 'events',
    refreshMs: live && following && !closed ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestEvents(runId, 250, { tenant, signal }, eventLevel, eventWindow);
      if (result.before === undefined || result.after === undefined)
        throw new Error('This service does not report event history coverage. Update the journal endpoint to browse the timeline.');
      const { rows, before, after } = result;
      const first = rows[0]?.event_id_text;
      const last = rows.at(-1)?.event_id_text;
      const coverage = before || after ? 'Partial history' : 'All matching events';
      const direction = following || (typeof eventWindow === 'object' && 'before' in eventWindow) ? 'newest first' : 'oldest first';
      const range = rows.length ? ` · IDs ${first}–${last} · ${direction}` : '';
      return { before, after, snapshot: captureRows(rows,
        `${coverage} · ${rows.length} loaded${range} · ${eventLevel || 'all levels'}`,
        { operation: 'app.ingest_run_events', run_id: runId, level: eventLevel, before, after, window: eventWindow }) };
    },
  });
  const earlier = eventsRead.data?.before;
  const later = eventsRead.data?.after;

  const childrenRead = useReadResource({
    key: JSON.stringify(['ingest-campaign-children', tenant, runId, closed]),
    enabled: valid && isCampaign && tab === 'campaign',
    refreshMs: live && !closed ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestRuns(200, { tenant, signal }, '', false, { kind: 'all', parentRunId: runId });
      return captureRows(result.rows, 'Child source runs belonging to this campaign.', { operation: 'app.ingest_runs', parent_run_id: runId });
    },
  });

  const fileColumns: ResultColumn<IngestFile>[] = [
    { key: 'status', label: 'Disposition', render: (file) => closed && file.status === 'running'
      ? <span title="The last file receipt said running. The run has ended.">No final receipt</span>
      : <Status value={file.status} /> },
    { key: 'file_label', label: 'File' },
    { key: 'records', label: 'Records', render: (file) => countersMeasured ? countText(file.records) : 'Not measured' },
    { key: 'file_id', label: 'File ID', render: (file) => file.file_id ? <code>{file.file_id}</code> : 'Not recorded' },
    { key: 'started_at', label: 'Started', render: (file) => file.started_at ? new Date(file.started_at).toLocaleString() : 'Not recorded' },
    { key: 'ended_at', label: 'Finished', render: (file) => file.ended_at ? new Date(file.ended_at).toLocaleString() : 'Not recorded' },
    { key: 'bytes', label: 'Bytes' },
    { key: 'error', label: 'Error' },
  ];

  const eventColumns: ResultColumn<IngestRunEvent>[] = [
    { key: 'occurred_at', label: 'Time', render: (ev) => new Date(ev.occurred_at).toLocaleTimeString() },
    { key: 'level', label: 'Level', render: (ev) => <Status value={ev.level} /> },
    { key: 'event_kind', label: 'Event', render: (ev) => <code>{ev.event_kind}</code> },
    { key: 'source_name', label: 'Source', render: (ev) => ev.source_name ?? '—' },
    { key: 'message', label: 'Message' },
  ];

  const childColumns: ResultColumn<IngestRun>[] = [
    { key: 'source_name', label: 'Source', render: (c) => <Button variant="ghost" onClick={() => onSelectRun(c.run_id)}>{c.source_name}</Button> },
    { key: 'status', label: 'Status', render: (c) => <Status value={c.status} /> },
    { key: 'phase', label: 'Phase', render: (c) => c.phase ?? '—' },
    { key: 'entities', label: 'Entities', render: (c) => countText(c.entities) },
    { key: 'throughput_rows_per_s', label: 'Load rate', render: (c) => c.load_rows_per_s != null ? `${countText(c.load_rows_per_s)} rows/s` : '—' },
  ];

  const fmtMs = (ms?: number | null) => ms == null ? '—' : `${(ms / 1000).toFixed(2)}s`;

  return (
    <Panel title={`Run telemetry · ${run?.source_name ?? runId}`} expandable actions={<Button variant="ghost" onClick={onClose}>Close details</Button>}>
      <div className={styles.toolbar}>
        <code>{runId}</code>
        {run?.trace_id && <Muted>Trace <code>{run.trace_id}</code></Muted>}
        {run?.host && <Muted>Host {run.host}{run.pid ? ` (pid ${run.pid})` : ''}</Muted>}
      </div>
      <div className={styles.toolbar}>
        <Button variant={tab === 'overview' ? 'primary' : 'ghost'} onClick={() => setTab('overview')}>Phases &amp; Counters</Button>
        {isCampaign && <Button variant={tab === 'campaign' ? 'primary' : 'ghost'} onClick={() => setTab('campaign')}>Campaign Sources</Button>}
        <Button variant={tab === 'events' ? 'primary' : 'ghost'} onClick={() => setTab('events')}>Event Timeline</Button>
        <Button variant={tab === 'files' ? 'primary' : 'ghost'} onClick={() => setTab('files')}>File Receipts</Button>
      </div>

      {tab === 'overview' && run && (
        <div className={styles.outputCounts}>
          <span><strong>{fmtMs(run.decompose_ms)}</strong><small>Decompose {run.decompose_mb_per_s != null ? `(${run.decompose_mb_per_s} MB/s)` : ''}</small></span>
          <span><strong>{fmtMs(run.verify_ms)}</strong><small>Recompose &amp; verify</small></span>
          <span><strong>{fmtMs(run.dedup_ms)}</strong><small>Dedup ({countText(run.presence_rounds)} rounds)</small></span>
          <span><strong>{fmtMs(run.copy_ms)}</strong><small>Structure load {run.load_rows_per_s != null ? `(${countText(run.load_rows_per_s)} rows/s)` : ''}</small></span>
          <span><strong>{fmtMs(run.publish_ms)}</strong><small>Publication</small></span>
          <span><strong>{fmtMs(run.gin_ms)}</strong><small>GIN drain</small></span>
          <span><strong>{countText(run.records_done)}</strong><small>Records</small></span>
          <span><strong>{countText(run.claims_staged)}</strong><small>Claims staged</small></span>
          <span><strong>{countText(run.compositions_reused)} / {countText(run.compositions_total)}</strong><small>Compositions reused</small></span>
          <span><strong>{countText(run.cached_roots)}</strong><small>Cached roots</small></span>
        </div>
      )}

      {tab === 'campaign' && isCampaign && (
        <>
          <ReadStatus label="Campaign child runs" resource={childrenRead} />
          {childrenRead.data && (
            <ResultWorkspace
              scopeKey={JSON.stringify(['ingest-campaign-children', tenant, runId])}
              label="Campaign sources"
              snapshot={childrenRead.data}
              columns={childColumns}
              rowLabel={(c) => c.source_name}
              selectable={false}
              compact
            />
          )}
        </>
      )}

      {tab === 'events' && (
        <>
          <div className={styles.toolbar}>
            <label className={styles.limitLabel}>
              Level
              <Select className={styles.limitSelect} value={eventLevel} onChange={(e) => { setEventLevel(e.target.value); setEventWindow('latest'); }}>
                <option value="">All levels</option>
                <option value="warning">Warnings</option>
                <option value="error">Errors</option>
                <option value="info">Info</option>
              </Select>
            </label>
            <Button variant="ghost" disabled={eventsRead.busy || eventWindow === 'first'} onClick={() => setEventWindow('first')}>First events</Button>
            <Button variant="ghost" disabled={eventsRead.busy || !earlier} onClick={() => earlier && setEventWindow({ before: earlier })}>Older events</Button>
            <Button variant="ghost" disabled={eventsRead.busy || !later} onClick={() => later && setEventWindow({ after: later })}>Newer events</Button>
            <Button variant={following ? 'primary' : 'ghost'} aria-pressed={following} onClick={() => setEventWindow('latest')}>
              {live && !closed ? 'Follow latest' : 'Latest events'}
            </Button>
            <Button variant="ghost" disabled={!valid || eventsRead.busy} onClick={() => void eventsRead.refresh()}>Refresh</Button>
          </div>
          <ReadStatus label="Run events" resource={eventsRead} />
          {eventsRead.data && (
            <ResultWorkspace
              scopeKey={eventScope}
              label="Structured event timeline"
              snapshot={eventsRead.data.snapshot}
              columns={eventColumns}
              rowLabel={(ev) => `${ev.event_kind}: ${ev.message}`}
              selectable={false}
              compact
            />
          )}
        </>
      )}

      {tab === 'files' && (
        <>
          {closed && filesRead.data?.rows.some(file => file.status === 'running') &&
            <p>This run ended with unfinished file receipts. The affected files have no recorded outcome.</p>}
          <div className={styles.toolbar}>
            <label className={styles.limitLabel}>
              Files
              <Select className={styles.limitSelect} value={limit} onChange={(event) => setLimit(event.target.value === 'all' ? 'all' : Number(event.target.value))}>
                <option value="all">All</option>
                {[250, 500, 1000, 5000].map((value) => <option key={value} value={value}>{value}</option>)}
              </Select>
            </label>
            {live && limit === 'all' && <Muted>Full file list is a snapshot. Refresh to read it again.</Muted>}
            <Button variant="ghost" disabled={!valid} onClick={() => void filesRead.refresh()}>Refresh</Button>
          </div>
          {!valid
            ? <ErrorText>The run address is not a UUID. Choose a run from the journal.</ErrorText>
            : <ReadStatus label="File receipts" resource={filesRead} />}
          {filesRead.data && (
            <ResultWorkspace
              scopeKey={JSON.stringify(['ingest-files', tenant, runId])}
              label="File history"
              snapshot={filesRead.data}
              columns={fileColumns}
              rowLabel={(file) => file.file_label}
              selectable={false}
              compact
            />
          )}
        </>
      )}
    </Panel>
  );
}
