import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Modal, Muted, Panel, ReadStatus, Toggle, useReadResource, Select } from '@ui';
import { ResultWorkspace, type ResultColumn } from '../ui/composites/ResultWorkspace/ResultWorkspace';
import { captureRows } from '../ui/lib/resultRows';
import { useAppStore } from '../store';
import { clearIngestRuns, closeIngestRun, ingestFiles, ingestRuns, type IngestFile, type IngestRun } from './api';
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
  const [limit, setLimit] = useState<number | 'all'>(25);
  const linked = params.get('linked') === 'true';
  const [confirming, setConfirming] = useState<IngestRun | null>(null);
  const [confirmClear, setConfirmClear] = useState(false);
  const [closing, setClosing] = useState(false);
  const [clearing, setClearing] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const closingRef = useRef(false);
  const expandedRun = params.get('run');
  const filter = params.get('source') ?? '';
  const sourceId = params.get('source_id')?.toLowerCase() || '';
  const valid = (id?: string | null) => !!id && /^[0-9a-f]{32}$/i.test(id);

  const runsRead = useReadResource({
    key: JSON.stringify(['ingest-runs', tenant, limit, sourceId, linked]),
    refreshMs: live ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestRuns(limit, { tenant, signal }, sourceId, linked);
      return captureRows(
        result.rows,
        result.truncated_at != null ? `Showing ${result.truncated_at} runs. Choose All for the complete list.` : 'All matching runs.',
        { operation: 'app.ingest_runs', requested_limit: limit },
      );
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

  const columns: ResultColumn<IngestRun>[] = [
    {
      key: 'source_name',
      label: 'Run',
      render: (run) => (
        <div className={styles.runIdentity}>
          {valid(run.source_id)
            ? <Link className={styles.source} to={'/explore/source/' + run.source_id!.toLowerCase()}>{run.source_name}</Link>
            : <><strong>{run.source_name}</strong>
              <Link to={'/explore/sources?sources=' + encodeURIComponent(run.source_name)}>Search by name</Link></>}
          {!run.substrate_generation && <span className={styles.progressPct}>Earlier receipt · witness present now</span>}
          <code className={styles.runId}>{run.source_id || 'Source ID unavailable'}</code>
          {run.layer != null && <span className={styles.progressPct}>Layer {run.layer}</span>}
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
          {run.throughput_status && <div><Status value={run.throughput_status} /></div>}
          <strong>{run.throughput_rows_per_s == null ? 'Rate not recorded' : `${countText(run.throughput_rows_per_s)} rows/s`}</strong>
          {run.throughput_compared && <span className={styles.progressPct}>Compared with baseline</span>}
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
            {expandedRun === run.run_id ? 'Hide files' : 'File receipts'}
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
            Runs
            <Select className={styles.limitSelect} value={limit} onChange={(event) => setLimit(event.target.value === 'all' ? 'all' : Number(event.target.value))}>
              <option value="all">All</option>
              {[10, 25, 50, 100, 500].map((value) => <option key={value} value={value}>{value}</option>)}
            </Select>
          </label>
          <Button variant="ghost" onClick={() => void runsRead.refresh()}>Refresh</Button>
          {canManage && (runsRead.data?.rows.length ?? 0) > 0 && (
            <Button variant="ghost" disabled={clearing} onClick={() => { setConfirmClear(true); setActionError(null); }}>
              Clear history
            </Button>
          )}
        </div>
        <ReadStatus label="Ingestion runs" resource={runsRead} />
        {sourceId && <p>{valid(sourceId) ? <>Exact source ID <code>{sourceId}</code></> : 'Invalid source ID.'}
          {' '}<Button variant="ghost" onClick={() => setParam('source_id', null)}>Clear source ID</Button></p>}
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
        <RunFiles
          key={JSON.stringify([tenant, expandedRun])}
          runId={expandedRun}
          tenant={tenant}
          live={live}
          linked={linked}
          run={selected}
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

function RunFiles({ runId, tenant, live, linked, run, onClose }: { linked: boolean; runId: string; tenant: string; live: boolean; run?: IngestRun; onClose: () => void }) {
  const [limit, setLimit] = useState<number | 'all'>(250);
  const closed = !!run && !OPEN_INGEST_STATES.has(run.status.toLowerCase());
  const countersMeasured = run?.file_counters_measured === true;
  const valid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(runId) || /^[0-9a-f]{32}$/i.test(runId);
  const filesRead = useReadResource({
    key: JSON.stringify(['ingest-files', tenant, runId, limit, linked, closed]),
    enabled: valid,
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

  const columns: ResultColumn<IngestFile>[] = [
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

  return (
    <Panel title="File receipts" expandable actions={<Button variant="ghost" onClick={onClose}>Close file receipts</Button>}>
      <code>{runId}</code>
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
          columns={columns}
          rowLabel={(file) => file.file_label}
          selectable={false}
          compact
        />
      )}
    </Panel>
  );
}
