import { useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Badge, Button, ErrorText, Input, Modal, Muted, Panel, ReadStatus, Select, useReadResource } from '@ui';
import { useAppStore } from '../store';
import {
  extractWikidataCartridge,
  fetchIngestSource,
  listIngestProcesses,
  listIngestSources,
  listWikidataCartridges,
  planIngestSource,
  startIngest,
  stopIngest,
  type IngestFetchReceipt,
  type IngestPlanResult,
  type IngestProcessReceipt,
  type IngestSourceEntry,
  type IngestStartReceipt,
  type WikidataCartridge,
  type WikidataExtractResult,
} from './ingestControlApi';
import styles from './Admin.module.css';

const PROCESS_REFRESH_MS = 5000;

export function IngestControl({ onStarted }: { onStarted?: () => void }) {
  const { tenant } = useAppStore();
  const [source, setSource] = useState('');
  const [custom, setCustom] = useState(false);
  const [path, setPath] = useState('');
  const [argumentsText, setArgumentsText] = useState('');
  const [starting, setStarting] = useState(false);
  const [fetching, setFetching] = useState(false);
  const [fetchReceipt, setFetchReceipt] = useState<IngestFetchReceipt | null>(null);
  const [planning, setPlanning] = useState(false);
  const [planResult, setPlanResult] = useState<IngestPlanResult | null>(null);
  const [stoppingPid, setStoppingPid] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [receipt, setReceipt] = useState<IngestStartReceipt | null>(null);
  const [processNote, setProcessNote] = useState<string | null>(null);
  const [review, setReview] = useState(false);
  const [stopTarget, setStopTarget] = useState<IngestProcessReceipt | null>(null);
  const [customQids, setCustomQids] = useState('');
  const [extractingCartridge, setExtractingCartridge] = useState<string | null>(null);
  const [extractResult, setExtractResult] = useState<WikidataExtractResult | null>(null);
  const submitting = useRef(false);
  const sourcesRead = useReadResource({
    key: JSON.stringify(['ingest-sources', tenant]),
    read: (signal) => listIngestSources({ tenant, signal }),
  });
  const processesRead = useReadResource({
    key: JSON.stringify(['ingest-processes', tenant]),
    refreshMs: PROCESS_REFRESH_MS,
    read: (signal) => listIngestProcesses({ tenant, signal }),
  });
  const cartridgesRead = useReadResource({
    key: JSON.stringify(['wikidata-cartridges', tenant]),
    read: (signal) => listWikidataCartridges({ tenant, signal }),
  });

  const entries: IngestSourceEntry[] = sourcesRead.data?.entries ?? [];
  const stagedSources = entries.filter((e) => e.kind === 'recipe_source' && e.staged_on_disk);
  const directLanes = entries.filter((e) => e.kind === 'direct_lane');
  const unstagedSources = entries.filter((e) => e.kind === 'recipe_source' && !e.staged_on_disk);
  const selectedEntry = entries.find((e) => e.name.toLowerCase() === source.trim().toLowerCase()) ?? null;

  async function runFetch(startIngestAfter: boolean) {
    const sourceName = source.trim();
    if (!sourceName) return;
    setFetching(true);
    setError(null);
    setFetchReceipt(null);
    setReceipt(null);
    try {
      const result = await fetchIngestSource({ source: sourceName, start_ingest: startIngestAfter }, { tenant });
      setFetchReceipt(result);
      await processesRead.refresh();
      onStarted?.();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setFetching(false);
    }
  }

  async function runPreviewPlan() {
    const sourceName = source.trim();
    if (!sourceName) return;
    setPlanning(true);
    setError(null);
    setPlanResult(null);
    try {
      setPlanResult(await planIngestSource(sourceName, { tenant }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setPlanning(false);
    }
  }

  async function start() {
    if (submitting.current) return;
    const sourceName = source.trim();
    if (!sourceName) {
      setError('Choose a source before starting ingestion.');
      return;
    }
    submitting.current = true;
    setStarting(true);
    setError(null);
    setReceipt(null);
    setProcessNote(null);
    try {
      const args = argumentsText.split('\n').map((value) => value.trim()).filter(Boolean);
      const result = await startIngest({
        source: sourceName,
        ...(path.trim() ? { path: path.trim() } : {}),
        ...(args.length ? { arguments: args } : {}),
      }, { tenant });
      setReceipt(result);
      setReview(false);
      await processesRead.refresh();
      onStarted?.();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      submitting.current = false;
      setStarting(false);
    }
  }

  async function runWikidataExtract(opts: { cartridge?: string; qids?: string[]; startIngest?: boolean }) {
    const label = opts.cartridge ?? 'custom';
    setExtractingCartridge(label);
    setError(null);
    setExtractResult(null);
    try {
      const res = await extractWikidataCartridge({
        ...(opts.cartridge ? { cartridge: opts.cartridge } : {}),
        ...(opts.qids && opts.qids.length > 0 ? { qids: opts.qids } : {}),
        start_ingest: opts.startIngest ?? false,
      }, { tenant });
      setExtractResult(res);
      await Promise.all([cartridgesRead.refresh(), sourcesRead.refresh(), processesRead.refresh()]);
      if (opts.startIngest) onStarted?.();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setExtractingCartridge(null);
    }
  }

  function selectCartridgeForIngest(cart: WikidataCartridge) {
    setCustom(false);
    setSource(cart.ingest_source);
    setPath(cart.staged_path ?? '');
    setPlanResult(null);
    setError(null);
  }

  async function stop(process: IngestProcessReceipt) {
    if (stoppingPid != null) return;
    setStoppingPid(process.pid);
    setError(null);
    setProcessNote(null);
    try {
      const result = await stopIngest(process.pid, { tenant });
      setProcessNote(result.note);
      setStopTarget(null);
      await processesRead.refresh();
      onStarted?.();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setStoppingPid(null);
    }
  }

  return <Panel title="New ingestion run">
    <p>Download declared datasets straight into the server data directory or ingest sources already staged on disk. For files on your computer, <Link to="/data">open the upload workspace</Link>.</p>
    <ReadStatus label="Available sources" resource={sourcesRead} />
    {sourcesRead.data?.cliAvailable === false && <ErrorText>The ingestion runner is not installed on this host. A platform administrator needs to repair the installation before a run can start.</ErrorText>}
    <div className={styles.ingestFormGrid}>
      <label className={styles.field}>
        <span>1. Source</span>
        <Select value={custom ? '__custom' : source} onChange={(event) => {
          setCustom(event.target.value === '__custom');
          setSource(event.target.value === '__custom' ? '' : event.target.value);
          setPlanResult(null);
        }} disabled={starting}>
          <option value="">Choose a source…</option>
          {entries.length > 0 ? (
            <>
              {stagedSources.length > 0 && (
                <optgroup label={`Staged on disk (${stagedSources.length})`}>
                  {stagedSources.map((entry) => (
                    <option key={entry.name} value={entry.name}>
                      {`${sourceName(entry.name)}${entry.registration_count != null ? ` (${entry.registration_count.toLocaleString()} registrations)` : ''}`}
                    </option>
                  ))}
                </optgroup>
              )}
              {directLanes.length > 0 && (
                <optgroup label="Direct path / media lanes">
                  {directLanes.map((entry) => (
                    <option key={entry.name} value={entry.name}>{sourceName(entry.name)}</option>
                  ))}
                </optgroup>
              )}
              {unstagedSources.length > 0 && (
                <optgroup label={`Configured recipes — not staged on host (${unstagedSources.length})`}>
                  {unstagedSources.map((entry) => (
                    <option key={entry.name} value={entry.name}>
                      {`${sourceName(entry.name)}${entry.registration_count != null ? ` (${entry.registration_count.toLocaleString()} registrations)` : ''}`}
                    </option>
                  ))}
                </optgroup>
              )}
            </>
          ) : (
            sourcesRead.data?.sources.map((key) => <option key={key} value={key}>{sourceName(key)}</option>)
          )}
          <option value="__custom">Other CLI source…</option>
        </Select>
      </label>
      <label className={styles.field}>
        <span>2. Server file or folder <em>{selectedEntry?.kind === 'direct_lane' ? 'required for direct lane' : 'optional for a configured source'}</em></span>
        <Input value={path} onChange={(event) => setPath(event.target.value)}
          placeholder={selectedEntry?.matched_path ?? 'Leave empty to use the configured source location'} autoComplete="off" disabled={starting} />
      </label>
      {custom && <label className={styles.field}><span>CLI source name</span><Input value={source} onChange={(event) => setSource(event.target.value)} placeholder="chess, model, recipe…" disabled={starting} /></label>}
    </div>
    {selectedEntry && (
      <div className={styles.processReceipt}>
        <Badge>{selectedEntry.stage_status}</Badge>
        {selectedEntry.fetchable && <Badge>{`fetchable (${selectedEntry.data_set ?? selectedEntry.fetch_kind})`}</Badge>}
        {selectedEntry.trust_class && <Badge>{selectedEntry.trust_class}</Badge>}
        {selectedEntry.registration_count != null && <Badge>{selectedEntry.registration_count.toLocaleString()} registrations</Badge>}
        {selectedEntry.matched_path && <code>{selectedEntry.matched_path}</code>}
        {selectedEntry.after.length > 0 && <Muted>{`After: ${selectedEntry.after.join(', ')}`}</Muted>}
      </div>
    )}
    <details className={styles.advanced}><summary>Advanced options</summary><label className={styles.field}>
      <span>Additional arguments <em>one argument per line</em></span><textarea value={argumentsText} onChange={(event) => setArgumentsText(event.target.value)} rows={3} placeholder={'--recursive\n--lang\nen'} disabled={starting} />
    </label><Muted>Source names and options use the installed ingestion runner. Arguments are passed directly without a shell.</Muted></details>
    <div className={styles.toolbar}>
      <Button
        variant="ghost"
        loading={fetching}
        disabled={starting || fetching || planning || !(selectedEntry?.kind === 'recipe_source' && selectedEntry.fetchable)}
        onClick={() => void runFetch(false)}
      >
        {selectedEntry?.staged_on_disk ? 'Verify / update on host' : 'Fetch to host'}
      </Button>
      <Button
        variant="ghost"
        loading={fetching}
        disabled={starting || fetching || planning || !sourcesRead.data?.cliAvailable || !(selectedEntry?.kind === 'recipe_source' && selectedEntry.fetchable)}
        onClick={() => void runFetch(true)}
      >
        Fetch &amp; ingest
      </Button>
      <Button
        variant="ghost"
        loading={planning}
        disabled={starting || fetching || planning || selectedEntry?.kind !== 'recipe_source' || !source.trim() || !sourcesRead.data?.cliAvailable}
        onClick={() => void runPreviewPlan()}
      >
        Preview (--plan)
      </Button>
      <Button disabled={starting || fetching || !source.trim() || !sourcesRead.data?.cliAvailable || !!sourcesRead.error} onClick={() => { setError(null); setReview(true); }}>
        Review run
      </Button>
      <Muted>Select any declared source to download/update it in the server data directory, preview resolved files (--plan), or start ingestion.</Muted>
    </div>
    {error && <ErrorText role="alert">{error}</ErrorText>}
    {fetchReceipt && <p className={styles.processEvent} role="status">
      {fetchReceipt.note} <strong>{`${fetchReceipt.dataset} → ${fetchReceipt.data_dir}`}</strong> (PID {fetchReceipt.pid}).
    </p>}
    {planResult && (
      <div className={styles.processReceipt}>
        <strong>{`Dry-run plan — ${sourceName(planResult.source)} (${planResult.ok ? 'ok' : `exit ${planResult.exit_code}`}, ${planResult.elapsed_ms}ms)`}</strong>
        {planResult.stdout && <pre className={styles.processCommand}>{planResult.stdout}</pre>}
        {planResult.stderr && <pre className={styles.processCommand}>{planResult.stderr}</pre>}
      </div>
    )}
    {receipt && <p className={styles.processEvent} role="status">
      Launched <strong>{sourceName(receipt.source)}</strong>. Follow live job output below and witness testimony in the table below.
    </p>}
    {processNote && <p className={styles.processEvent} role="status">{processNote}</p>}

    <div className={styles.processHeader}>
      <strong>Wikidata catalog &amp; ID-addressable cartridges</strong>
      <Button variant="ghost" onClick={() => void cartridgesRead.refresh()}>Refresh cartridges</Button>
    </div>
    <ReadStatus label="Wikidata cartridges" resource={cartridgesRead} />
    {cartridgesRead.data && (
      <div className={styles.processList}>
        <Muted>
          {cartridgesRead.data.dump_present
            ? `Local Wikidata dump available at ${cartridgesRead.data.dump_path}`
            : 'No local Wikidata dump detected — extraction queries Wikidata API online by Q/P ID.'}
        </Muted>
        {cartridgesRead.data.cartridges.map((cart) => (
          <section key={cart.id} className={styles.processReceipt} aria-label={`Wikidata cartridge ${cart.id}`}>
            <div>
              <strong>{cart.id}</strong>{' '}
              <Badge>{cart.staged_on_disk ? `staged (${cart.staged_files} files)` : 'not staged'}</Badge>{' '}
              {cart.emit_formulas && <Badge>formulas</Badge>}{' '}
              {cart.include_all_properties && <Badge>all P-properties</Badge>}{' '}
              {cart.property_selectors.length > 0 && <Badge>{cart.property_selectors.length} props</Badge>}{' '}
              {cart.class_selectors.length > 0 && <Badge>{cart.class_selectors.length} classes</Badge>}{' '}
              {cart.seed_ids.length > 0 && <Badge>{cart.seed_ids.length} seeds</Badge>}
            </div>
            <p>{cart.description}</p>
            <div className={styles.toolbar}>
              <Button variant="ghost" disabled={starting} onClick={() => selectCartridgeForIngest(cart)}>
                Load in run form
              </Button>
              <Button
                variant="ghost"
                loading={extractingCartridge === cart.id}
                disabled={extractingCartridge !== null || !cartridgesRead.data?.extractor_available}
                onClick={() => void runWikidataExtract({ cartridge: cart.id, startIngest: false })}
              >
                Extract cartridge
              </Button>
              <Button
                loading={extractingCartridge === cart.id}
                disabled={extractingCartridge !== null || !cartridgesRead.data?.extractor_available || !sourcesRead.data?.cliAvailable}
                onClick={() => void runWikidataExtract({ cartridge: cart.id, startIngest: true })}
              >
                Extract &amp; ingest
              </Button>
            </div>
          </section>
        ))}
        <section className={styles.processReceipt} aria-label="Custom Wikidata IDs">
          <strong>Extract custom Wikidata Q / P identifiers</strong>
          <div className={styles.ingestFormGrid}>
            <label className={styles.field}>
              <span>Wikidata IDs <em>comma or space separated (e.g. Q187235, Q205966, Q167)</em></span>
              <Input
                value={customQids}
                onChange={(event) => setCustomQids(event.target.value)}
                placeholder="Q187235, Q205966, Q167"
                disabled={extractingCartridge !== null}
              />
            </label>
          </div>
          <div className={styles.toolbar}>
            <Button
              variant="ghost"
              loading={extractingCartridge === 'custom'}
              disabled={extractingCartridge !== null || !customQids.trim() || !cartridgesRead.data?.extractor_available}
              onClick={() => {
                const qids = customQids.split(/[\s,;]+/).map((s) => s.trim()).filter(Boolean);
                if (qids.length > 0) void runWikidataExtract({ qids, startIngest: false });
              }}
            >
              Extract IDs
            </Button>
            <Button
              loading={extractingCartridge === 'custom'}
              disabled={extractingCartridge !== null || !customQids.trim() || !cartridgesRead.data?.extractor_available || !sourcesRead.data?.cliAvailable}
              onClick={() => {
                const qids = customQids.split(/[\s,;]+/).map((s) => s.trim()).filter(Boolean);
                if (qids.length > 0) void runWikidataExtract({ qids, startIngest: true });
              }}
            >
              Extract IDs &amp; ingest
            </Button>
          </div>
        </section>
        {extractResult && (
          <div className={styles.processReceipt} role="status">
            <strong>
              {extractResult.status === 'started'
                ? `Wikidata extract started (${extractResult.mode}${extractResult.pid != null ? `, PID ${extractResult.pid}` : ''})`
                : `Wikidata extract (${extractResult.mode}) — ${extractResult.ok ? 'ok' : `exit ${extractResult.exit_code ?? 'error'}`}${extractResult.elapsed_ms != null ? ` in ${extractResult.elapsed_ms}ms` : ''}`}
            </strong>
            {extractResult.note && <p>{extractResult.note}</p>}
            <code>{extractResult.output_dir}</code>
            {extractResult.stdout && <pre className={styles.processCommand}>{extractResult.stdout}</pre>}
            {extractResult.stderr && <pre className={styles.processCommand}>{extractResult.stderr}</pre>}
          </div>
        )}
      </div>
    )}

    <div className={styles.processHeader}>
      <strong>Active ingestion jobs</strong>
      <Button variant="ghost" onClick={() => void processesRead.refresh()}>Refresh jobs</Button>
    </div>
    <ReadStatus label="Ingest processes" resource={processesRead} />
    {processesRead.data && (processesRead.data.data.length === 0
      ? <Muted>No active jobs started by this server. Earlier and externally started runs appear below.</Muted>
      : <div className={styles.processList}>
        {processesRead.data.data.map((process) => <section key={process.pid} className={styles.processReceipt} aria-label={`${process.source} process ${process.pid}`}>
          <div>
            <strong>{sourceName(process.source)}</strong>
            <span className={styles.progressPct}>Started {new Date(process.started_at).toLocaleString()}</span>
          </div>
          <details open><summary>Job details & live output</summary>
            <p>Process {process.pid}</p>
            <code className={styles.processCommand}>{[process.cli, ...process.arguments].join(' ')}</code>
            {process.stdout && <pre className={styles.processCommand}>{process.stdout}</pre>}
            {process.stderr && <pre className={styles.processCommand}>{process.stderr}</pre>}
          </details>
          <Button variant="ghost" loading={stoppingPid === process.pid} disabled={stoppingPid != null} onClick={() => setStopTarget(process)}>
            Stop job…
          </Button>
        </section>)}
      </div>)}
    {(processesRead.data?.completed?.length ?? 0) > 0 && (
      <div className={styles.processList}>
        <strong>Completed / failed runs</strong>
        {processesRead.data!.completed!.map((done) => (
          <section key={`${done.pid}:${done.ended_at}`} className={styles.processReceipt}>
            <div>
              <strong>{`${sourceName(done.source)} — ${done.status}${done.exit_code != null ? ` (exit ${done.exit_code})` : ''}`}</strong>
              <span className={styles.progressPct}>{`Ended ${new Date(done.ended_at).toLocaleString()}`}</span>
            </div>
            {(done.stdout || done.stderr || done.cli) && (
              <details>
                <summary>Exit log</summary>
                {done.cli && <code className={styles.processCommand}>{[done.cli, ...(done.arguments ?? [])].join(' ')}</code>}
                {done.stdout && <pre className={styles.processCommand}>{done.stdout}</pre>}
                {done.stderr && <pre className={styles.processCommand}>{done.stderr}</pre>}
              </details>
            )}
          </section>
        ))}
      </div>
    )}
    <Modal open={review} onClose={() => { if (!starting) setReview(false); }} title="Review ingestion run" actions={<>
      <Button variant="ghost" disabled={starting} onClick={() => setReview(false)}>Back</Button>
      <Button loading={starting} disabled={starting} onClick={() => void start()}>Start run</Button></>}>
      <dl className={styles.reviewDetails}><dt>Source</dt><dd>{sourceName(source)}</dd><dt>Server</dt><dd>{sourcesRead.data?.host ?? window.location.host}</dd><dt>Location</dt><dd>{path.trim() || 'Configured source location'}</dd><dt>Destination</dt><dd>Shared substrate</dd></dl>
      {argumentsText.trim() && <details><summary>Additional arguments</summary><pre>{argumentsText}</pre></details>}
      <p>The run continues if you leave this page. Progress and completion appear in the ingestion journal.</p>{error && <ErrorText role="alert">{error}</ErrorText>}
    </Modal>
    <Modal open={stopTarget !== null} onClose={() => { if (stoppingPid === null) setStopTarget(null); }} title="Stop ingestion job?" actions={<>
      <Button variant="ghost" disabled={stoppingPid !== null} onClick={() => setStopTarget(null)}>Keep running</Button>
      <Button loading={stoppingPid !== null} disabled={stoppingPid !== null} onClick={() => stopTarget && void stop(stopTarget)}>Stop job</Button></>}>
      <p>Stop {sourceName(stopTarget?.source ?? '')} on this server. Data already committed remains available; stopping does not undo an ingestion.</p>{error && <ErrorText role="alert">{error}</ErrorText>}
    </Modal>
  </Panel>;
}

const SOURCE_NAMES: Record<string, string> = { document: 'Documents', repo: 'Code repository', code: 'Source code', tabular: 'Tables', parquet: 'Parquet data',
  wordnet: 'WordNet', wiktionary: 'Wiktionary', framenet: 'FrameNet', ud: 'Universal Dependencies', omw: 'Open Multilingual WordNet',
  unicode: 'Unicode', conceptnet: 'ConceptNet', chess: 'Chess games', model: 'Model snapshot', 'rgba-image': 'Images', 'track-audio': 'Audio', 'frame-video': 'Video',
  openmath: 'OpenMath CDs', 'unicode-math': 'Unicode Math (TR #25)', 'latex-math': 'LaTeX Math Crosswalk',
  'wikidata-catalog': 'Wikidata Property & Class Catalog', 'wikidata-math': 'Wikidata Mathematics & Formulas',
  metamath: 'Metamath (set.mm)', oeis: 'OEIS Integer Sequences', mathlib4: 'Lean 4 Mathlib4', 'the-algorithms': 'The Algorithms (Polyglot)',
  'alpoge-rh-2026': 'Alpoge RH 2026 (Nov, Lean 4 + PDF)', 'openai-erh-2026': 'OpenAI ERH 2026 (Dec, Lean 4 + LaTeX + PDF)' };
function sourceName(source: string) { return SOURCE_NAMES[source] ?? source; }
