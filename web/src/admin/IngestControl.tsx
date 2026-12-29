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
  startCategoryIngest,
  startIngest,
  stopIngest,
  type IngestBasketItemInput,
  type IngestCategorySummary,
  type IngestFetchReceipt,
  type IngestPlanResult,
  type IngestProcessReceipt,
  type IngestSourceEntry,
  type IngestStartReceipt,
  type WikidataCartridge,
  type WikidataExtractResult,
} from './ingestControlApi';
import { IngestBasketQueue } from './IngestBasketQueue';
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
  const [categoryReview, setCategoryReview] = useState<IngestCategorySummary | null>(null);
  const [planningCategory, setPlanningCategory] = useState<string | null>(null);
  const [startingCategory, setStartingCategory] = useState(false);
  const [stopTarget, setStopTarget] = useState<IngestProcessReceipt | null>(null);
  const [customQids, setCustomQids] = useState('');
  const [extractingCartridge, setExtractingCartridge] = useState<string | null>(null);
  const [extractResult, setExtractResult] = useState<WikidataExtractResult | null>(null);
  const [basket, setBasket] = useState<IngestBasketItemInput[]>([]);
  const [canonicalOrder, setCanonicalOrder] = useState(true);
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
  const categories: IngestCategorySummary[] = sourcesRead.data?.categories ?? [];
  const entryByName = new Map(entries.map((e) => [e.name, e]));
  const directLanes = sourcesRead.data?.direct_inputs ?? entries.filter((e) => e.kind === 'direct_lane');
  const bulkCategories = categories.filter((c) => !c.opt_in);
  const optInCategory = categories.find((c) => c.opt_in) ?? null;
  const selectGroups = categories.filter((c) => !c.virtual);
  const selectedEntry = [...entries, ...directLanes].find((e) => e.name.toLowerCase() === source.trim().toLowerCase()) ?? null;

  async function runCategoryPlan(cat: IngestCategorySummary) {
    setPlanningCategory(cat.id);
    setError(null);
    setPlanResult(null);
    try {
      const target = cat.id === 'foundation' ? 'foundation' : `category:${cat.id}`;
      setPlanResult(await planIngestSource(target, { tenant }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      setPlanningCategory(null);
    }
  }

  async function confirmCategoryStart(cat: IngestCategorySummary) {
    if (submitting.current) return;
    submitting.current = true;
    setStartingCategory(true);
    setError(null);
    setReceipt(null);
    setProcessNote(null);
    try {
      const result = await startCategoryIngest(cat.id, { tenant });
      setReceipt(result);
      setCategoryReview(null);
      await processesRead.refresh();
      onStarted?.();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
    } finally {
      submitting.current = false;
      setStartingCategory(false);
    }
  }

  function selectSourceForIngest(name: string) {
    setCustom(false);
    setSource(name);
    setPath('');
    setPlanResult(null);
    setError(null);
  }

  function basketKey(item: IngestBasketItemInput) {
    return `${item.kind ?? 'source'}:${item.source.toLowerCase()}:${item.path ?? ''}`;
  }

  const basketKeys = new Set(basket.map(basketKey));

  function addToBasket(items: IngestBasketItemInput[]) {
    setBasket((prev) => {
      const existing = new Set(prev.map(basketKey));
      const next = [...prev];
      for (const item of items) {
        const key = basketKey(item);
        if (!existing.has(key)) {
          existing.add(key);
          next.push(item);
        }
      }
      return next;
    });
  }

  function toggleSourceInBasket(name: string) {
    const item: IngestBasketItemInput = { kind: 'source', source: name };
    const key = basketKey(item);
    setBasket((prev) => (prev.some((x) => basketKey(x) === key)
      ? prev.filter((x) => basketKey(x) !== key)
      : [...prev, item]));
  }

  function addCurrentFormToBasket() {
    const sourceName = source.trim();
    if (!sourceName) return;
    const args = argumentsText.split('\n').map((v) => v.trim()).filter(Boolean);
    addToBasket([{
      kind: 'source',
      source: sourceName,
      ...(path.trim() ? { path: path.trim() } : {}),
      ...(args.length ? { arguments: args } : {}),
    }]);
  }

  function addCategoryPendingToBasket(cat: IngestCategorySummary) {
    const stagedUnadmitted = cat.sources.filter((name) => {
      const e = entryByName.get(name);
      return e && e.staged_on_disk && !(e.registration_count && e.registration_count > 0);
    });
    const chosen = stagedUnadmitted.length > 0 ? stagedUnadmitted : cat.sources;
    addToBasket(chosen.map((name) => ({ kind: 'source', source: name })));
  }

  function moveBasket(index: number, delta: -1 | 1) {
    setBasket((prev) => {
      const target = index + delta;
      if (target < 0 || target >= prev.length) return prev;
      const next = [...prev];
      const [moved] = next.splice(index, 1);
      next.splice(target, 0, moved);
      return next;
    });
  }

  function removeBasket(index: number) {
    setBasket((prev) => prev.filter((_, i) => i !== index));
  }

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
    {sourcesRead.data?.registration_issue && <ErrorText>{sourcesRead.data.registration_issue}</ErrorText>}
    <Muted>Admission status reflects live witness registrations in the substrate, enriched with approximate testimony counts and the latest application journal receipt.</Muted>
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
          {selectGroups.length > 0 ? (
            <>
              {selectGroups.map((cat) => (
                <optgroup key={cat.id} label={`${cat.label} (${cat.admitted_count}/${cat.source_count} admitted · ${cat.staged_count} staged)`}>
                  {cat.sources.map((name) => {
                    const entry = entryByName.get(name);
                    const subLabel = entry?.sub_witness_count ? ` (+${entry.sub_witness_count} groups)` : '';
                    const attLabel = entry?.admitted_attestations != null && entry.admitted_attestations > 0
                      ? ` · ~${entry.admitted_attestations.toLocaleString()} claims` : '';
                    const status = !entry
                      ? ''
                      : entry.registration_count != null
                        ? ` · admitted${subLabel}${attLabel}`
                        : entry.staged_on_disk
                          ? ' · staged'
                          : ` · ${entry.stage_status}`;
                    return (
                      <option key={name} value={name}>
                        {`${sourceName(name)}${status}`}
                      </option>
                    );
                  })}
                </optgroup>
              ))}
              {directLanes.length > 0 && (
                <optgroup label="Direct path / media lanes">
                  {directLanes.map((entry) => (
                    <option key={entry.name} value={entry.name}>{sourceName(entry.name)}</option>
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
        <div className={styles.processBadgeStrip}>
          <Badge>{selectedEntry.stage_status}</Badge>
          {selectedEntry.category && <Badge>{selectedEntry.category}</Badge>}
          {selectedEntry.foundation && <Badge>foundation</Badge>}
          {selectedEntry.opt_in && <Badge>opt-in</Badge>}
          {selectedEntry.fetchable && <Badge>{`fetchable (${selectedEntry.data_set ?? selectedEntry.fetch_kind})`}</Badge>}
          {selectedEntry.trust_class && <Badge>{selectedEntry.trust_class}</Badge>}
          {selectedEntry.registered_witness_ids?.map(id =>
            <Link key={id} to={'/operator?section=ingest&source_id=' + id + '&linked=true'}>Receipts for {id}</Link>)}
        </div>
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
      <Button
        variant="ghost"
        disabled={starting || fetching || !source.trim() || !sourcesRead.data?.cliAvailable || !!sourcesRead.error}
        onClick={addCurrentFormToBasket}
      >
        + Add to basket
      </Button>
      <Button disabled={starting || fetching || !source.trim() || !sourcesRead.data?.cliAvailable || !!sourcesRead.error} onClick={() => { setError(null); setReview(true); }}>
        Review run
      </Button>
      <Muted>Select sources into the basket to run sequentially, or start a single run (auto-queued if another ingest is active).</Muted>
    </div>
    {error && <ErrorText role="alert">{error}</ErrorText>}
    {fetchReceipt && <p className={styles.processEvent} role="status">
      {fetchReceipt.note} <strong>{`${fetchReceipt.dataset} → ${fetchReceipt.data_dir}`}</strong>{fetchReceipt.pid ? ` (PID ${fetchReceipt.pid})` : ''}.
    </p>}
    {planResult && (
      <div className={styles.processReceipt}>
        <strong>{`Dry-run plan — ${sourceName(planResult.source)} (${planResult.ok ? 'ok' : `exit ${planResult.exit_code}`}, ${planResult.elapsed_ms}ms)`}</strong>
        {planResult.stdout && <pre className={styles.processCommand}>{planResult.stdout}</pre>}
        {planResult.stderr && <pre className={styles.processCommand}>{planResult.stderr}</pre>}
      </div>
    )}
    {receipt && <p className={styles.processEvent} role="status">
      {receipt.status === 'queued'
        ? <>Queued <strong>{sourceName(receipt.source)}</strong>{receipt.queue_position ? ` (#${receipt.queue_position} in queue)` : ''} — runs automatically after the active job completes.</>
        : <>Launched <strong>{sourceName(receipt.source)}</strong>. Follow live job output below and witness testimony in the table below.</>}
    </p>}
    {processNote && <p className={styles.processEvent} role="status">{processNote}</p>}

    <IngestBasketQueue
      tenant={tenant}
      cliAvailable={sourcesRead.data?.cliAvailable !== false}
      basket={basket}
      canonicalOrder={canonicalOrder}
      onCanonicalOrderChange={setCanonicalOrder}
      onMoveBasket={moveBasket}
      onRemoveBasket={removeBasket}
      onClearBasket={() => setBasket([])}
      onBasketQueued={async (note) => {
        setProcessNote(note);
        await processesRead.refresh();
        onStarted?.();
      }}
      queue={processesRead.data?.queue}
      entryByName={entryByName}
      formatSource={sourceName}
      onQueueChanged={async () => {
        await processesRead.refresh();
        onStarted?.();
      }}
    />

    {categories.length > 0 && (
      <>
        <div className={styles.processHeader}>
          <strong>Corpus categories (deduplication-ordered)</strong>
          <Button variant="ghost" onClick={() => void sourcesRead.refresh()}>Refresh catalog</Button>
        </div>
        <Muted>
          Every corpus is grouped canonically from <code>Laplace-Engine/recipes</code> and ordered smallest-to-largest within dependencies so later corpora reuse prior entities. Click any source pill to load it into the form above.
        </Muted>
        <div className={styles.categoryList}>
          {bulkCategories.map((cat) => (
            <section
              key={cat.id}
              className={cat.id === 'foundation' ? `${styles.categoryCard} ${styles.categoryCardHighlight}` : styles.categoryCard}
              aria-label={`Corpus category ${cat.label}`}
            >
              <div className={styles.categoryCardHead}>
                <div className={styles.categoryBadges}>
                  <strong>{cat.label}</strong>
                  <Badge>{`${cat.source_count} ${cat.source_count === 1 ? 'source' : 'sources'}`}</Badge>
                  <Badge>{`${cat.staged_count}/${cat.source_count} staged`}</Badge>
                  {cat.admitted_count > 0 && <Badge>{`${cat.admitted_count} linked to registered witnesses`}</Badge>}
                  {cat.id === 'foundation' && <Badge>bootstrap</Badge>}
                </div>
                <div className={styles.categoryActions}>
                  <Button
                    variant="ghost"
                    disabled={starting || startingCategory || !sourcesRead.data?.cliAvailable}
                    onClick={() => addCategoryPendingToBasket(cat)}
                  >
                    + Basket staged
                  </Button>
                  <Button
                    variant="ghost"
                    loading={planningCategory === cat.id}
                    disabled={starting || startingCategory || planningCategory !== null || !sourcesRead.data?.cliAvailable}
                    onClick={() => void runCategoryPlan(cat)}
                  >
                    Preview (--plan)
                  </Button>
                  <Button
                    disabled={starting || startingCategory || !sourcesRead.data?.cliAvailable || !!sourcesRead.error}
                    onClick={() => { setError(null); setCategoryReview(cat); }}
                  >
                    {cat.id === 'foundation' ? 'Ingest foundation' : 'Ingest category'}
                  </Button>
                </div>
              </div>
              <p className={styles.categoryDesc}>{cat.description}</p>
              <details className={styles.categorySources} open={cat.source_count <= 6}>
                <summary>{`Ordered sources (${cat.source_count})`}</summary>
                <div className={styles.sourceChipList}>
                  {cat.sources.map((name, idx) => {
                    const entry = entryByName.get(name);
                    const isRegistered = (entry?.registration_count ?? 0) > 0;
                    const isStaged = entry?.staged_on_disk ?? false;
                    const inBasket = basketKeys.has(`source:${name.toLowerCase()}:`);
                    return (
                      <span key={name} className={styles.sourceChipWrap}>
                        <button
                          type="button"
                          className={`${styles.sourceChip} ${isRegistered ? styles.sourceChipAdmitted : isStaged ? styles.sourceChipStaged : styles.sourceChipMissing} ${inBasket ? styles.sourceChipSelected : ''}`}
                          title={`${idx + 1}. ${name} — ${isRegistered ? `${entry!.registration_count!.toLocaleString()} registrations` : entry?.stage_status ?? 'configured'}`}
                          onClick={() => selectSourceForIngest(name)}
                        >
                          <span className={styles.sourceChipNum}>{idx + 1}.</span> {sourceName(name)}
                        </button>
                        <button
                          type="button"
                          className={`${styles.sourceChipToggle} ${inBasket ? styles.sourceChipSelected : ''}`}
                          title={inBasket ? `Remove ${name} from basket` : `Add ${name} to basket`}
                          aria-label={inBasket ? `Remove ${sourceName(name)} from basket` : `Add ${sourceName(name)} to basket`}
                          onClick={() => toggleSourceInBasket(name)}
                        >
                          {inBasket ? '✓' : '+'}
                        </button>
                      </span>
                    );
                  })}
                </div>
              </details>
            </section>
          ))}
          {optInCategory && (
            <section className={`${styles.categoryCard} ${styles.optInCard}`} aria-label={`Corpus category ${optInCategory.label}`}>
              <div className={styles.categoryCardHead}>
                <div className={styles.categoryBadges}>
                  <strong>{optInCategory.label}</strong>
                  <Badge>isolated · opt-in only</Badge>
                  <Badge>{`${optInCategory.source_count} sources`}</Badge>
                </div>
                <Muted>Excluded from Foundation &amp; bulk sweeps</Muted>
              </div>
              <p className={styles.categoryDesc}>{optInCategory.description}</p>
              <div className={styles.sourceChipList}>
                {optInCategory.sources.map((name) => {
                  const entry = entryByName.get(name);
                  const isStaged = entry?.staged_on_disk ?? false;
                  return (
                    <button
                      key={name}
                      type="button"
                      className={`${styles.sourceChip} ${isStaged ? styles.sourceChipStaged : styles.sourceChipMissing}`}
                      title={`Select ${name} individually in the run form`}
                      onClick={() => selectSourceForIngest(name)}
                    >
                      {sourceName(name)}
                    </button>
                  );
                })}
              </div>
            </section>
          )}
        </div>
      </>
    )}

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
          <section key={cart.id} className={`${styles.processReceipt} ${styles.cartridge}`} aria-label={`Wikidata cartridge ${cart.id}`}>
            <div>
              <strong>{cart.id}</strong>{' '}
              <Badge>{cart.staged_on_disk ? `staged (${cart.staged_files} files)` : 'not staged'}</Badge>{' '}
              {cart.emit_formulas && <Badge>formulas</Badge>}{' '}
              {cart.emit_fide_links && <Badge>fide-links</Badge>}{' '}
              {cart.include_all_properties && <Badge>all P-properties</Badge>}{' '}
              {cart.property_selectors.length > 0 && <Badge>{cart.property_selectors.length} props</Badge>}{' '}
              {cart.class_selectors.length > 0 && <Badge>{cart.class_selectors.length} classes</Badge>}{' '}
              {(cart.sparql_selectors?.length ?? 0) > 0 && <Badge>{cart.sparql_selectors!.length} queries</Badge>}{' '}
              {cart.seed_ids.length > 0 && <Badge>{cart.seed_ids.length} seeds</Badge>}
            </div>
            <p>{cart.description}</p>
            <div className={styles.toolbar}>
              <Button variant="ghost" disabled={starting} onClick={() => selectCartridgeForIngest(cart)}>
                Load in run form
              </Button>
              <Button
                variant="ghost"
                disabled={starting || !cart.staged_on_disk}
                onClick={() => addToBasket([{ kind: 'source', source: cart.ingest_source, ...(cart.staged_path ? { path: cart.staged_path } : {}) }])}
              >
                + Basket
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
        <section className={`${styles.processReceipt} ${styles.cartridge}`} aria-label="Custom Wikidata IDs">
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
          <div className={styles.processReceiptHeader}>
            <strong>{sourceName(process.source)}</strong>
            <span className={styles.progressPct}>Started {new Date(process.started_at).toLocaleString()}</span>
            <Button variant="ghost" loading={stoppingPid === process.pid} disabled={stoppingPid != null} onClick={() => setStopTarget(process)}>
              Stop job…
            </Button>
          </div>
          <details open><summary>Job details &amp; live output</summary>
            <p>Process {process.pid}</p>
            <code className={styles.processCommand}>{[process.cli, ...process.arguments].join(' ')}</code>
            {process.stdout && <pre className={styles.processCommand}>{process.stdout}</pre>}
            {process.stderr && <pre className={styles.processCommand}>{process.stderr}</pre>}
          </details>
        </section>)}
      </div>)}
    {(processesRead.data?.completed?.length ?? 0) > 0 && (
      <div className={styles.processList}>
        <strong>Completed / failed runs</strong>
        {processesRead.data!.completed!.map((done) => (
          <section key={`${done.pid}:${done.ended_at}`} className={styles.processReceipt}>
            <div className={styles.processReceiptHeader}>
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
    <Modal open={categoryReview !== null} onClose={() => { if (!startingCategory) setCategoryReview(null); }} title={`Ingest ${categoryReview?.label ?? 'category'}`} actions={<>
      <Button variant="ghost" disabled={startingCategory} onClick={() => setCategoryReview(null)}>Back</Button>
      <Button loading={startingCategory} disabled={startingCategory} onClick={() => categoryReview && void confirmCategoryStart(categoryReview)}>Start category run</Button></>}>
      {categoryReview && (
        <>
          <dl className={styles.reviewDetails}>
            <dt>Category</dt><dd>{categoryReview.label} (<code>{categoryReview.id}</code>)</dd>
            <dt>Server</dt><dd>{sourcesRead.data?.host ?? window.location.host}</dd>
            <dt>Sources</dt><dd>{categoryReview.source_count} total ({categoryReview.staged_count} staged on disk, {categoryReview.admitted_count} linked to registered witnesses)</dd>
            <dt>CLI equivalent</dt><dd><code>{categoryReview.id === 'foundation' ? 'laplace ingest --foundation' : `laplace ingest --category ${categoryReview.id}`}</code></dd>
          </dl>
          <p>Sources execute sequentially in deduplication order (existing witnesses and files are skipped idempotently; opt-in/local sources are excluded):</p>
          <pre className={styles.replyBox}>{categoryReview.sources.map((s, i) => `${i + 1}. ${sourceName(s)} (${s})`).join('\n')}</pre>
          {error && <ErrorText role="alert">{error}</ErrorText>}
        </>
      )}
    </Modal>
    <Modal open={stopTarget !== null} onClose={() => { if (stoppingPid === null) setStopTarget(null); }} title="Stop ingestion job?" actions={<>
      <Button variant="ghost" disabled={stoppingPid !== null} onClick={() => setStopTarget(null)}>Keep running</Button>
      <Button loading={stoppingPid !== null} disabled={stoppingPid !== null} onClick={() => stopTarget && void stop(stopTarget)}>Stop job</Button></>}>
      <p>Stop {sourceName(stopTarget?.source ?? '')} on this server. Data already committed remains available; stopping does not undo an ingestion.</p>{error && <ErrorText role="alert">{error}</ErrorText>}
    </Modal>
  </Panel>;
}

const SOURCE_NAMES: Record<string, string> = {
  foundation: 'Foundation',
  document: 'Documents', repo: 'Code repository', code: 'Source code', tabular: 'Tables', parquet: 'Parquet data',
  unicode: 'Unicode (UCD)', 'iso-639': 'ISO 639 Languages', cili: 'CILI Concepts',
  'universal-dependencies-tools': 'UD Schema & Tools', 'roget-thesaurus': "Roget's Thesaurus",
  'open-english-wordnet': 'Open English WordNet', brown: 'Brown Corpus',
  'princeton-wordnet': 'Princeton WordNet 3.0', wordnet: 'WordNet',
  mapnet: 'MapNet', wordframenet: 'WordFrameNet', verbatlas: 'VerbAtlas',
  verbnet: 'VerbNet', 'verbnet-gl': 'VerbNet GL', propbank: 'PropBank',
  semlink: 'SemLink', 'predicate-matrix': 'Predicate Matrix',
  'open-multilingual-wordnet': 'Open Multilingual WordNet', omw: 'Open Multilingual WordNet',
  framenet: 'FrameNet', framebase: 'FrameBase', 'atomic-2020': 'ATOMIC 2020', 'atomic-10x': 'ATOMIC 10x',
  hatecheck: 'HateCheck', xstest: 'XSTest', sghatecheck: 'SGHateCheck',
  'social-bias-frames': 'Social Bias Frames', 'real-toxicity-prompts': 'RealToxicityPrompts',
  'prosocial-dialog': 'ProsocialDialog', 'measuring-hate-speech': 'Measuring Hate Speech',
  'social-chemistry-101': 'Social Chemistry 101',
  toxigen: 'ToxiGen', 'civil-comments': 'Civil Comments',
  'natural-earth': 'Natural Earth', geonames: 'GeoNames',
  tokenizers: 'Model Tokenizers',
  openmath: 'OpenMath CDs', 'unicode-math': 'Unicode Math (TR #25)', 'latex-math': 'LaTeX Math Crosswalk',
  'wikidata-catalog': 'Wikidata Property & Class Catalog', 'wikidata-cili-world': 'Wikidata CILI World', 'wikidata-world-core': 'Wikidata World Core', 'wikidata-math': 'Wikidata Mathematics & Formulas', 'wikidata-chess': 'Wikidata Chess',
  metamath: 'Metamath (set.mm)', oeis: 'OEIS Integer Sequences', mathlib4: 'Lean 4 Mathlib4',
  'the-algorithms': 'The Algorithms (Polyglot)',
  'alpoge-rh-2026': 'Alpoge RH 2026 (Lean 4 + PDF)', 'openai-erh-2026': 'OpenAI ERH 2026 (Lean 4 + LaTeX + PDF)',
  openings: 'Lichess Chess Openings', 'eco-json': 'ECO JSON Chess Openings', 'chess-systems': 'Chess Opening Systems',
  fide: 'FIDE Rating List', 'fide-links': 'Curated FIDE Links',
  'chess-books': 'Chess Study Books', 'laplace-chess': 'Laplace Played Games', 'chess-com': 'Chess.com Archive',
  twic: 'The Week in Chess', 'lumbras-otb-elite': "Lumbra's OTB Elite (2400+)", 'lumbras-otb': "Lumbra's OTB (Full)", 'lumbras-online': "Lumbra's Online", 'lumbras-gigabase': "Lumbra's GigaBase (Combined)",
  syzygy: 'Syzygy Tablebases', chess: 'Chess games',
  'laplace-assets': 'Laplace Media Assets', coco: 'COCO Visual Corpus',
  'sloane-electrical': 'Sloane Electrical Dictionary', 'webster-1913': "Webster's 1913",
  'britannica-1911': 'Britannica 1911', 'project-gutenberg': 'Project Gutenberg',
  'wsd-evaluation-framework': 'WSD Evaluation Framework',
  'universal-dependencies-documentation': 'UD Documentation', 'universal-dependencies': 'Universal Dependencies', ud: 'Universal Dependencies',
  'wiktionary-kaikki': 'Wiktionary (Kaikki)', wiktionary: 'Wiktionary', conceptnet: 'ConceptNet',
  tatoeba: 'Tatoeba', opensubtitles: 'OpenSubtitles', wikidata: 'Wikidata (Full Dump)', wikipedia: 'Wikipedia',
  'laplace-operational': 'Laplace Operational Seeds', 'workspace-code': 'Workspace Source Code',
  'agent-transcripts': 'Agent Transcripts (Personal)',
  model: 'Model snapshot', 'rgba-image': 'Images', 'track-audio': 'Audio', 'frame-video': 'Video',
};
function sourceName(source: string) {
  if (source.startsWith('category:')) {
    const slug = source.slice('category:'.length);
    return `Category: ${slug}`;
  }
  return SOURCE_NAMES[source] ?? source;
}
