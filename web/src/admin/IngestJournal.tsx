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
  const fileText = run.file_counters_measured !== true || run.files_done == null
    ? null : files ? progressText(files.done, files.total) : countText(run.files_done);
  const byteText = bytes ? `${formatBytes(bytes.done)} / ${formatBytes(bytes.total)}`
    : run.input_units_done == null ? null : `${formatBytes(run.input_units_done)} read`;
  return (
    <div className={styles.runProgress}>
      <div className={styles.progressHeading}>
        <strong>{bytes ? byteText : files ? `Files ${fileText}` : byteText ?? (active ? 'Waiting for counts' : 'No byte count')}</strong>
        {current && <span>{current.percentage}</span>}
      </div>
      {current
        ? <progress className={styles.progressBar} max={current.total} value={current.done} aria-label={bytes ? 'Byte progress' : 'File progress'} />
        : active && <progress className={styles.progressBar} aria-label="Ingestion in progress" />}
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
  const [limit, setLimit] = useState(25);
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
    key: JSON.stringify(['ingest-runs', tenant, limit]),
    refreshMs: live ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestRuns(limit, { tenant, signal });
      return captureRows(
        result.rows,
        `Up to ${limit} requested run receipts${result.truncated_at != null ? `; transport truncated at ${result.truncated_at}` : ''}. Older runs may exist.`,
        { operation: 'app.ingest_runs', requested_limit: limit },
      );
    },
  });

  useEffect(() => {
    if (refreshSignal > 0) void runsRead.refresh();
  }, [refreshSignal]);

  function setParam(name: string, value: string | null, replace = false) {
    const next = new URLSearchParams(params);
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
          {run.phase && <strong>{run.phase}</strong>}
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

  const snapshot = runsRead.data && sourceId ? {
    ...runsRead.data, id: runsRead.data.id + '/' + sourceId,
    rows: runsRead.data.rows.filter(row => valid(sourceId) && row.source_id?.toLowerCase() === sourceId),
    context: {...runsRead.data.context, source_id:sourceId},
    boundary: runsRead.data.boundary + ' Restricted to exact source ID ' + sourceId + '.',
  } : runsRead.data;
  const open = snapshot?.rows.filter((run) => OPEN_INGEST_STATES.has(run.status.toLowerCase())).length;

  return (
    <>
      <Panel title="Ingestion runs" expandable>
        <Muted>Only journaled runs appear here. <Link to="/explore/sources">Browse source registrations</Link></Muted>
        <div className={styles.toolbar}>
          <label className={styles.liveLabel}>
            <Toggle checked={live} onCheckedChange={setLive} aria-label="Live refresh" />
            Live · {REFRESH_MS / 1000}s
          </label>
          <label className={styles.limitLabel}>
            Runs
            <Select className={styles.limitSelect} value={limit} onChange={(event) => setLimit(Number(event.target.value))}>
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
        {open != null && <Muted>{open} open · {snapshot?.rows.length ?? 0} of {runsRead.data?.rows.length} recent runs in scope.</Muted>}
        {sourceId && snapshot?.rows.length === 0 && <p>No matching ID in the returned runs. Earlier runs may exist.</p>}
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
        <Muted>Progress measures input processed. Run counters report committed inserts. File receipts include skipped files and staged work. Check source registration separately.</Muted>
      </Panel>

      {expandedRun && (
        <RunFiles
          key={JSON.stringify([tenant, expandedRun])}
          runId={expandedRun}
          tenant={tenant}
          live={live}
          countersMeasured={runsRead.data?.rows.find((run) => run.run_id === expandedRun)?.file_counters_measured === true}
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
        <p>Removes completed, failed, and cancelled receipts from the application database and deletes any stale progress stream files. Active running ingests and substrate data are untouched.</p>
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

function RunFiles({ runId, tenant, live, countersMeasured, onClose }: { runId: string; tenant: string; live: boolean; countersMeasured: boolean; onClose: () => void }) {
  const [limit, setLimit] = useState(250);
  const valid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(runId) || /^[0-9a-f]{32}$/i.test(runId);
  const filesRead = useReadResource({
    key: JSON.stringify(['ingest-files', tenant, runId, limit]),
    enabled: valid,
    refreshMs: live ? REFRESH_MS : 0,
    read: async (signal) => {
      const result = await ingestFiles(runId, limit, { tenant, signal });
      return captureRows(
        result.rows,
        `Requested up to ${limit} file receipts for run ${runId}; active and failed files are returned first${result.truncated_at != null ? `; transport truncated at ${result.truncated_at}` : ''}.`,
        { operation: 'app.ingest_run_files', run_id: runId, requested_limit: limit },
      );
    },
  });

  const columns: ResultColumn<IngestFile>[] = [
    { key: 'status', label: 'Disposition', render: (file) => <Status value={file.status} /> },
    { key: 'file_label', label: 'File' },
    { key: 'records', label: 'Records', render: (file) => countersMeasured ? countText(file.records) : 'Not measured' },
    { key: 'entities', label: 'Staged entities', render: (file) => countersMeasured ? countText(file.entities) : 'Not measured' },
    { key: 'physicalities', label: 'Staged physicalities', render: (file) => countersMeasured ? countText(file.physicalities) : 'Not measured' },
    { key: 'attestations', label: 'Staged attestations', render: (file) => countersMeasured ? countText(file.attestations) : 'Not measured' },
    { key: 'bytes', label: 'Bytes' },
    { key: 'error', label: 'Error' },
  ];

  return (
    <Panel title="File receipts" expandable actions={<Button variant="ghost" onClick={onClose}>Close file receipts</Button>}>
      <code>{runId}</code>
      <div className={styles.toolbar}>
        <label className={styles.limitLabel}>
          Files
          <Select className={styles.limitSelect} value={limit} onChange={(event) => setLimit(Number(event.target.value))}>
            {[250, 500, 1000, 5000].map((value) => <option key={value} value={value}>{value}</option>)}
          </Select>
        </label>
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
