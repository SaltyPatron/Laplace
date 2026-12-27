import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useAccess } from '../../auth/access';
import { useImportJobs } from '../LinkedGameImport';
import { apiGet, apiPost } from '../../api/client';
import {
  Alert,
  Button,
  Chip,
  Muted,
  Panel,
  SegmentedControl,
  ReadStatus, useReadResource,
  Tooltip, TooltipContent, TooltipTrigger,
} from '@ui';
import {
  ENGINE_LABELS,
  experimentFor,
  experimentsInCategory,
  LAB_CATEGORIES,
  LAB_EXPERIMENTS,
  normalizeKind,
  type LabCategory,
} from './experiments';
import { streamLabEvents, type LabEvent, type LabJob, type LabCatalog } from './sse';
import { LiveBoard, type LabBoardState } from './LiveBoard';
import { FALLBACK_JOBS, JOB_FIELDS, paramsFor, requiresFor } from './jobFields';
import { ExperimentCard, LabField, LabRow, stateStyle } from './ExperimentParts';
import styles from './ExperimentRunner.module.css';

export interface ExperimentRunnerProps {
  /** Lab categories shown here; each experiment kind belongs to exactly one category. */
  categories: LabCategory[];
  initialKind: string;
}

/**
 * Pick an experiment from the given categories, set its parameters, start it as a server
 * job, and stream its feed.
 */
export function ExperimentRunner({ categories, initialKind }: ExperimentRunnerProps) {
  const importSurface = categories.length === 1 && categories[0] === 'import';
  const access = useAccess();
  const canIngest = !access.error && !!access.data?.platform.permissions.includes('ingestion.manage');
  const catalogRead = useReadResource({key: 'chess-lab-catalog', read: signal => apiGet<LabCatalog>('/chess/lab/catalog', {signal})});
  const catalog = catalogRead.data;
  const importJobs = useImportJobs(true);
  const {reload: refresh} = importJobs;
  const [selectedJob, setSelectedJob] = useState<LabJob | null>(null);
  const [progress, setProgress] = useState<LabJob['summary'] | null>(null);
  const [streamError, setStreamError] = useState('');
  const [events, setEvents] = useState<LabEvent[]>([]);
  const [boards, setBoards] = useState<Record<number, LabBoardState>>({});
  const [lastGame, setLastGame] = useState<number | null>(null);
  const [kind, setKind] = useState(initialKind);
  const [preferredProvider, setPreferredProvider] = useState<'chesscom' | 'lichess'>('chesscom');
  const [drafts, setDrafts] = useState<Record<string, Record<string, string>>>({});
  const [starting, setStarting] = useState(false);
  const [ingestingId, setIngestingId] = useState<string | null>(null);
  const [ingestNote, setIngestNote] = useState<string | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const esRef = useRef<AbortController | null>(null);

  useEffect(() => () => esRef.current?.abort(), []);

  const jobSpecs = catalog?.jobs ?? FALLBACK_JOBS;
  const activeSpec = useMemo(() => jobSpecs.find((j) => j.kind === kind), [jobSpecs, kind]);
  const experiment = experimentFor(kind);
  const online = kind === 'player-games-fetch' || kind === 'player-profile';
  const draftKey = online ? kind + ':' + preferredProvider : kind;
  const params = { ...paramsFor(kind, activeSpec), ...drafts[draftKey] };
  if (online) params.site = preferredProvider;
  const writes = params.ingest === 'true';
  const fields = (JOB_FIELDS[kind] ?? []).filter(f =>
    !(kind === 'fide-roster' && params.population === 'all-linked' && f.key === 'limit') &&
    !(params.all === 'true' && (f.key === 'max' || f.key === 'maxPerPlayer')) &&
    !(kind === 'fide-profile' && !writes && ['all','max','site'].includes(f.key)));
  const importSource = kind.startsWith('fide-') ? 'fide' : (params.site === 'lichess' ? 'lichess' : 'chesscom');
  const chooseImportSource = (source: string) => {
    if (source === 'fide') {
      setKind('fide-search');
      return;
    }
    const provider = source === 'lichess' ? 'lichess' : 'chesscom';
    setPreferredProvider(provider);
    const nextKind = kind === 'player-games-fetch' || kind === 'player-profile' ? kind : 'player-profile';
    setKind(nextKind);
  };

  const engines = catalog?.engines ?? {};
  const relevantEngines = useMemo(() => {
    const needed = new Set(
      LAB_EXPERIMENTS.filter((e) => categories.includes(e.category)).flatMap((e) => e.requires ?? []),
    );
    return Object.entries(engines).filter(([name]) => needed.has(name));
  }, [engines, categories]);
  const missingEngines = requiresFor(experiment).filter((name) => !engines[name]?.found);
  const badNumber = fields.find(f => {
    if (f.type !== 'number') return false;
    const n = Number(params[f.key]);
    return !params[f.key]?.trim() || !Number.isInteger(n) || n < f.min || n > (f.max ?? 2147483647);
  });
  const needsFide = kind === 'fide-profile' || (kind === 'player-profile' && writes);
  const effect = kind === 'fide-search' ? 'Looks up FIDE records'
    : kind === 'fide-roster' ? writes ? 'Imports games for the selected cohort' : 'Lists profiles only'
    : kind === 'fide-profile' ? writes ? 'Imports games using an existing link' : 'Looks up the profile only'
    : kind === 'player-profile' ? writes ? 'Writes a curated identity link' : 'Saves profile artifacts only'
    : kind === 'player-games-fetch' ? !writes ? 'Downloads PGN without admitting games'
      : params.fideId?.trim() ? 'Writes games and a curated identity link' : 'Writes games only'
    : null;
  const actionText = kind === 'fide-search' ? 'Find players'
    : kind === 'fide-roster' ? writes ? 'Import cohort games' : 'Browse roster'
    : kind === 'player-profile' ? writes ? 'Link identity' : 'Fetch profile'
    : kind === 'player-games-fetch' && !writes ? 'Download PGN'
    : kind === 'fide-profile' && !writes ? 'Inspect profile'
    : importSurface ? 'Import games' : 'Start experiment';
  const blockedReason = importSurface && kind !== 'fide-search' && !canIngest
    ? 'This operation requires ingestion management access.'
    : kind === 'fide-roster' && activeSpec && !activeSpec.default?.population
      ? 'The server does not support roster selection yet. Update Chess Lab before importing.'
    : !activeSpec ? 'Waiting for a supported operation from the server.'
    : badNumber ? `Enter a valid whole number for ${badNumber.label}.`
    : online && !params.user?.trim() ? 'Enter a provider username.'
    : (needsFide || params.fideId?.trim()) && !/^[0-9]{4,12}$/.test(params.fideId?.trim() ?? '')
      ? 'Enter a FIDE ID of 4 to 12 digits.'
    : missingEngines.length > 0
    ? `Install ${missingEngines.map((n) => ENGINE_LABELS[n] ?? n).join(', ')} on the server`
    : kind === 'fide-search' && (params.query ?? '').trim().length < 2
      ? 'Enter at least two characters for a FIDE search'
      : null;

  // Jobs whose kind belongs to one of this runner's categories.
  const visibleJobs = useMemo(
    () => (importJobs.data ?? []).filter((j) => {
      const exp = experimentFor(j.kind);
      return exp !== undefined && categories.includes(exp.category);
    }),
    [importJobs.data, categories],
  );
  const selected = selectedJob ? visibleJobs.find(j => j.id === selectedJob.id) ?? selectedJob : visibleJobs[0];
  const active = selected && progress && (selected.state === 'Pending' || selected.state === 'Running')
    ? {...selected, summary:progress} : selected;
  const pgnNames = Object.keys(active?.artifacts ?? {}).filter(name => name.endsWith('.pgn'));
  const activeRunning = active?.state === 'Running' || active?.state === 'Pending';
  const progressPct = active && active.summary.total > 0
    ? Math.min(100, Math.round((100 * active.summary.done) / active.summary.total))
    : 0;

  const openJob = useCallback((job: LabJob) => {
    setSelectedJob(job);
    setStreamError('');
    setProgress(null);
    setIngestNote(null);
    setEvents([]);
    setBoards({});
    setLastGame(null);
    esRef.current?.abort();
    const ac = new AbortController();
    esRef.current = ac;
    void (async () => {
      try {
        for await (const evt of streamLabEvents(job.id, ac.signal)) {
          if (ac.signal.aborted) return;
          if (evt.fen !== undefined && evt.game !== undefined) {
            // Board frames arrive at ~4/s/game — route them to the live board, not the log feed.
            const b: LabBoardState = {
              game: evt.game, ply: evt.ply ?? 0, uci: evt.uci ?? '',
              fen: evt.fen, white: evt.white, black: evt.black,
            };
            setBoards((prev) => ({ ...prev, [b.game]: b }));
            setLastGame(b.game);
            continue;
          }
          setEvents(prev => [...prev, evt]);
          if (evt.done !== undefined && evt.total !== undefined) {
            setProgress({done:evt.done, total:evt.total, message:evt.label});
          }
        }
      } catch (error) {
        if (!ac.signal.aborted) setStreamError(error instanceof Error ? error.message : String(error));
      }
      if (!ac.signal.aborted) void refresh();
    })();
  }, [refresh]);

  const startJob = async () => {
    if (starting || activeRunning || blockedReason) return;
    setStarting(true);
    setErr(null);
    try {
      const config = Object.fromEntries(fields.map(field => [field.key, params[field.key]]));
      if (kind === 'player-games-fetch' && !config.fideId?.trim()) config.providerOnly = 'true';
      const r = await apiPost<{ jobId: string }>('/chess/lab/start', { kind, config });
      openJob({ id: r.jobId, kind, config, state: 'Pending', summary: { done: 0, total: 0 }, artifacts: {} });
      void refresh();
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setStarting(false);
    }
  };

  const stopJob = async () => {
    if (!active) return;
    try { await apiPost(`/chess/lab/stop/${active.id}`, {}); void refresh(); } catch (e) { setErr(e instanceof Error ? e.message : String(e)); }
  };

  const ingestArtifact = async (jobId: string) => {
    if (ingestingId) return;
    setIngestingId(jobId);
    setErr(null);
    setIngestNote(null);
    try {
      const res = await apiPost<{ parsed: number; ingested: number | null; alreadyPresent: number | null }>(
        `/chess/lab/jobs/${jobId}/ingest`,
        {},
      );
      setIngestNote(`${res.parsed} games parsed · ${res.ingested ?? 'unknown'} new · ${res.alreadyPresent ?? 'unknown'} already present`);
      void refresh();
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setIngestingId(null);
    }
  };

  return (
    <div className={styles.runner}>
      {/* Server binary readiness, shown only for binaries an experiment in these categories requires. */}
      {catalog && relevantEngines.length > 0 && (
        <section className={styles.engineBar} aria-label="Server engine status">
          <span className={styles.engineBarLabel}>Server tools</span>
          {relevantEngines.map(([name, e]) => (
            <Tooltip key={name}>
              <TooltipTrigger asChild>
                <Chip variant={e.found ? 'engineOk' : 'engineMissing'}>
                  {ENGINE_LABELS[name] ?? name} {e.found ? '✓' : '✗'}
                </Chip>
              </TooltipTrigger>
              <TooltipContent>
                {e.found ? e.path : 'Not found — check deploy/secrets/chess-lab.env'}
                {e.source ? ` (${e.source})` : ''}
              </TooltipContent>
            </Tooltip>
          ))}

        </section>
      )}

      <ReadStatus label="Job catalog" resource={catalogRead} />
      <ReadStatus label="Recent jobs" resource={importJobs} />
      {err && <Alert>{err}</Alert>}

      {importSurface && (
        <Panel title="Choose a source">
          <SegmentedControl
            value={importSource}
            onValueChange={chooseImportSource}
            options={['fide', 'chesscom', 'lichess']}
            optionLabels={{ fide: 'FIDE', chesscom: 'CHESS.COM', lichess: 'LICHESS' }}
            label="Profile source"
          />
          <Muted className={styles.sourceHelp}>
            Choose an account to import games. The job reports fetched games separately from changes to the database.
          </Muted>
        </Panel>
      )}

      <Panel title="Choose an experiment">
        {LAB_CATEGORIES.filter((cat) => categories.includes(cat.id)).map((cat) => (
          <div key={cat.id} className={styles.categoryBlock}>
            <div className={styles.categoryHead}>
              <strong>{cat.label}</strong>
              <Muted>{cat.blurb}</Muted>
            </div>
            <div className={styles.experimentGrid} role="listbox" aria-label={cat.label}>
              {experimentsInCategory(cat.id).map((exp) => (
                <ExperimentCard
                  key={exp.kind}
                  exp={exp}
                  selected={kind === exp.kind}
                  blocked={requiresFor(exp).some((n) => !engines[n]?.found)}
                  onSelect={() => setKind(exp.kind)}
                />
              ))}
            </div>
          </div>
        ))}
      </Panel>

      {experiment && (
        <Panel className={styles.detailPanel}>
          <div className={styles.detailHead}>
            <div>
              <h4 className={styles.detailTitle}>{experiment.title}</h4>
              <p className={styles.detailTagline}>{experiment.tagline}</p>
            </div>
            <div className={styles.badges}>
              {experiment.recordsLive && <Chip variant="engineOk">Records live</Chip>}
              {!experiment.recordsLive && <Chip>{effect ?? 'Analysis'}</Chip>}
              {blockedReason && requiresFor(experiment).length > 0 && (
                <Chip variant="engineMissing">Missing deps</Chip>
              )}
            </div>
          </div>
          <p className={styles.detailDesc}>{experiment.description}</p>
          <div className={styles.detailCols}>
            <div>
              <h5 className={styles.detailSubhead}>What to expect</h5>
              <ul className={styles.detailList}>
                {experiment.expect.map((line) => <li key={line}>{line}</li>)}
              </ul>
            </div>
            <div>
              <h5 className={styles.detailSubhead}>Tips</h5>
              <ul className={styles.detailList}>
                {experiment.tips.map((line) => <li key={line}>{line}</li>)}
              </ul>
            </div>
          </div>
        </Panel>
      )}

      <Panel title="Parameters">
        {fields.length === 0 ? (
          <Muted>No parameters — this experiment reads directly from the substrate.</Muted>
        ) : (
          <div className={styles.form}>
            {fields.map((f) => (
              <LabField key={f.key} field={f} value={params[f.key] ?? ''}
                        onChange={v => {
                          if (online && f.key === 'site') chooseImportSource(v);
                          else setDrafts(prev => ({ ...prev, [draftKey]:{ ...prev[draftKey], [f.key]:v } }));
                        }} />
            ))}
          </div>
        )}
        <div className={styles.actions}>
          {kind === 'fide-roster' && <Muted>
            {writes ? 'Write games' : 'Preview only'} · {params.population === 'all-linked' ? 'all eligible ranked players'
              : `top ${params.limit} ${params.population === 'linked' ? 'with eligible accounts' : 'ranked'}`} · {params.everyAccount === 'true'
              ? params.site === 'auto' ? 'every account on both sites' : 'every matching account' : 'one preferred account per player'} · {params.all === 'true'
              ? 'full available archives' : `up to ${params.maxPerPlayer} games per account, oldest first`}
          </Muted>}
          <Button onClick={() => void startJob()} disabled={!!blockedReason || starting || activeRunning} loading={starting}>
            {starting ? 'Starting…' : activeRunning ? 'Running…' : actionText}
          </Button>
          <Button variant="ghost" onClick={() => void stopJob()} disabled={!activeRunning}>Stop</Button>
          {blockedReason && <span className={styles.blocked}>{blockedReason}</span>}
        </div>
      </Panel>

      {visibleJobs.length > 0 && (
        <Panel className={styles.jobs} title="Recent jobs">
          <ul className={styles.jobList}>
            {visibleJobs.map((j) => {
              const title = experimentFor(j.kind)?.title ?? j.kind;
              return (
                <li key={j.id} className={j.id === active?.id ? styles.jobItemSelected : undefined}>
                  <Button variant="ghost" className={styles.jobBtn} onClick={() => openJob(j)}>
                    <span className={stateStyle(j.state)}>{j.state}</span>
                    <span className={styles.jobKind}>{title}</span>
                    <Muted className={styles.jobSummary}>{j.summary.message ?? `${j.summary.done}/${j.summary.total}`}</Muted>
                  </Button>
                </li>
              );
            })}
          </ul>
        </Panel>
      )}

      {active && (
        <Panel title={<>{experimentFor(active.kind)?.title ?? active.kind} <Muted className={stateStyle(active.state)}>{active.state}</Muted></>}>
          {active.summary.total > 0 && (
            <div className={styles.progressWrap} aria-label="Job progress">
              <div className={styles.progressBar} style={{ width: `${progressPct}%` }} />
              <span className={styles.progressLabel}>{active.summary.done} / {active.summary.total} ({progressPct}%)</span>
            </div>
          )}
          {active.summary.message && <Muted className={styles.jobMessage}>{active.summary.message}</Muted>}
          {pgnNames.map(name => (
            <div className={styles.artifactRow} key={name}>
              <a href={`/chess/lab/jobs/${active.id}/artifact/${encodeURIComponent(name)}`} download>Download {name}</a>
              {normalizeKind(active.kind) === 'player-games-fetch' || normalizeKind(active.kind).startsWith('fide-') ? (
                <Muted>{active.state === 'Completed' && active.config?.ingest === 'true'
                  ? 'PGN processing completed. New game count unavailable.'
                  : 'Use the provider import to write games with their original source.'}</Muted>
              ) : experimentFor(active.kind)?.recordsLive || name !== 'games.pgn' ? (
                <Muted>Source PGN. See the job receipt for the recording outcome.</Muted>
              ) : (
                <Button
                  onClick={() => void ingestArtifact(active.id)}
                  disabled={ingestingId !== null}
                  loading={ingestingId === active.id}
                >
                  {ingestingId === active.id ? 'Ingesting…' : 'Ingest PGN to substrate'}
                </Button>
              )}
              {ingestNote && <Muted>{ingestNote}</Muted>}
            </div>
          ))}
        </Panel>
      )}

      {lastGame !== null && (
        <Panel title="Live board">
          <LiveBoard boards={boards} lastGame={lastGame} />
        </Panel>
      )}

      <Panel className={styles.feed} title="Live feed">
        <Muted className={styles.feedHint}>Logs, progress, metrics, and result tables appear here as the job runs.</Muted>
        {/* The feed scrolls, so it needs to be reachable by keyboard — an
            overflow region with no tabindex traps its content for anyone not
            using a pointer (axe: scrollable-region-focusable). */}
        {/* tabIndex only — a role here would override the list semantics and
            orphan the <li> children (axe: listitem). */}
        <ul className={styles.events} tabIndex={0} aria-label="Live feed">
          {streamError && <li><Alert>Job feed interrupted. {streamError} <Button onClick={() => selectedJob && openJob(selectedJob)}>Reconnect</Button></Alert></li>}
          {events.map((e, i) => <LabRow key={i} e={e} jobs={importJobs} />)}
          {events.length === 0 && <li><Muted>Select a job or start an experiment to see live output.</Muted></li>}
        </ul>
      </Panel>
    </div>
  );
}
