import { useEffect, useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { Alert, Button, ErrorText, Input, LoadingText, Muted, Panel, ReadStatus, Select, Stack, Table, Td, Th } from '@ui';
import { LinkedGameImport, useImportJobs } from '../LinkedGameImport';
import { useAccess } from '../../auth/access';
import { StatCard } from '../../explore/components/StatCard';
import { chessGame, chessPlayer, linkChessPlayerFide, playerPath, searchFidePlayers } from './api';
import { GameBoard } from './GameBoard';
import { isAuditTab, PlayerAuditPanel, type AuditTab } from './PlayerAuditPanel';
import { OutcomeChip, RecordCell, recordText, scoreText } from './RecordBar';
import type {
  ChessFideLinkReceipt,
  ChessFideProfile,
  ChessGameResponse,
  ChessPlayerAlias,
  ChessPlayerResponse,
  ChessRecord,
  FideSearchCandidate,
} from './types';
import { DeepestOpeningCell, useDeepestOpenings } from '../openings/Openings';
import styles from './ChessDb.module.css';

const PAGE = 25;

function aliasKindLabel(kind: ChessPlayerAlias['kind']): string {
  switch (kind) {
    case 'chesscom': return 'Chess.com';
    case 'lichess': return 'Lichess';
    case 'fide': return 'FIDE';
  }
}

/**
 * One player, addressed by the name as a PGN White/Black tag writes it: the record and
 * its colour splits, the source's own Elo tags, opponents, and games, each game and
 * opponent linked to its own page. Every count is read from the server; the page derives
 * none of them.
 */
export function PlayerPage() {
  const { name } = useParams();
  return <PlayerRecord key={name} name={name} />;
}

function PlayerRecord({ name }: { name?: string }) {
  const [params, setParams] = useSearchParams();
  const requested = params.get('analysis');
  const mode = isAuditTab(requested) ? requested : null;
  const [lastMode, setLastMode] = useState<AuditTab | null>(mode);
  useEffect(() => { if (mode) setLastMode(mode); }, [mode]);
  const setMode = (tab: AuditTab | null) => {
    const next = new URLSearchParams(params);
    if (tab) next.set('analysis', tab); else next.delete('analysis');
    setParams(next, { preventScrollReset: true });
  };
  const [section, setSection] = useState<string | null>(null);
  const jump = (id: string) => {
    setSection(id);
    if (requested !== null) setMode(null);
  };
  useEffect(() => {
    // Wait for the route to commit so the target is no longer hidden.
    if (requested !== null || !section) return;
    const target = document.getElementById(section);
    target?.focus({ preventScroll: true });
    target?.scrollIntoView({ block: 'start' });
    setSection(null);
  }, [requested, section]);
  const access = useAccess();
  const canManageIngest = !access.error
    && (access.data?.platform.permissions.includes('ingestion.manage') ?? false);
  const [player, setPlayer] = useState<ChessPlayerResponse | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [latest, setLatest] = useState<ChessGameResponse | null>(null);
  const [latestErr, setLatestErr] = useState<string | null>(null);
  const [refreshTick, setRefreshTick] = useState(0);
  const rawOffset = Number(params.get('offset') ?? 0);
  const offset = Number.isFinite(rawOffset) && rawOffset > 0
    ? Math.floor(rawOffset / PAGE) * PAGE
    : 0;

  // One read gives the record, ratings, opponents and this page of games.
  useEffect(() => {
    if (!name) return;
    const controller = new AbortController();
    let stale = false;
    setErr(null);
    // Paging keeps the record on screen; another player clears it.
    setPlayer((current) => (current?.name === name ? current : null));
    chessPlayer(name, { limit: PAGE, offset }, { signal: controller.signal })
      .then((p) => { if (!stale) setPlayer(p); })
      .catch((e) => { if (!stale) setErr(e instanceof Error ? e.message : String(e)); });
    return () => { stale = true; controller.abort(); };
  }, [name, offset, refreshTick]);

  const games = player && player.offset === offset ? player.games : null;
  const latestGame = offset === 0 && games && games.length > 0 ? games[0] : null;
  // One batched opening read for the page of games.
  const deepest = useDeepestOpenings(games);
  useEffect(() => {
    let stale = false;
    setLatest(null);
    setLatestErr(null);
    if (!latestGame) return () => { stale = true; };
    const controller = new AbortController();
    chessGame(latestGame.id, { signal: controller.signal })
      .then((g) => { if (!stale) setLatest(g); })
      .catch((e) => { if (!stale) setLatestErr(e instanceof Error ? e.message : String(e)); });
    return () => { stale = true; controller.abort(); };
  }, [latestGame?.id]);

  if (err) return <ErrorText>{err}</ErrorText>;
  if (!player) return <LoadingText>Reading the career…</LoadingText>;

  const movePage = (value: number) => {
    const next = new URLSearchParams(params);
    if (value > 0) next.set('offset', String(value)); else next.delete('offset');
    setParams(next);
  };

  return (
    <Stack gap={4}>
      <header className={styles.hero}>
        <nav className={styles.crumbs}>
          <Link to="/chess">Players</Link> <span>/</span> <span>{player.name}</span>
        </nav>
        <div className={styles.heroNameLine}>
          {player.fide?.title ? <span className={styles.titleBadge}>{player.fide.title}</span> : null}
          <h2>{player.name}</h2>
          {player.fide ? <span className={styles.fideIdTag}>FIDE {player.fide.id}</span> : null}
        </div>
        <Muted>
          {player.overall.games === 0
            ? player.fide
              ? 'Official FIDE profile · no recorded games in this database yet.'
              : 'No recorded games under this name.'
            : `${player.overall.games.toLocaleString()} recorded games under this name`}
        </Muted>
        {player.overall.games > 0 && (
          <nav className={styles.auditControls} aria-label="Player sections">
            <Button variant={mode ? 'ghost' : 'primary'} aria-pressed={!mode} onClick={() => setMode(null)}>Profile</Button>
            {latestGame && <Button variant="ghost" onClick={() => jump('player-replay')}>Replay latest game</Button>}
            <Button variant="ghost" onClick={() => jump('player-games')}>Browse games</Button>
            <Button variant={mode ? 'primary' : 'ghost'} aria-pressed={!!mode} onClick={() => setMode(mode ?? lastMode ?? 'signatures')}>
              Career analysis
            </Button>
          </nav>
        )}
      </header>

      {requested !== null && !mode && <ErrorText>Unknown analysis view. Choose a player section above.</ErrorText>}
      {player.overall.games > 0 && (mode || lastMode) && (
        <div hidden={!mode}>
          <PlayerAuditPanel playerName={player.name} recorded={player.overall.games} revision={refreshTick}
            tab={mode ?? lastMode!} setTab={setMode} />
        </div>
      )}
      <div hidden={!!mode}>
        <Stack gap={4}>
          {player.fide ? (
            <FideProfilePanel key={player.fide.id} fide={player.fide} aliases={player.aliases ?? []} currentName={player.name}
              canImport={canManageIngest} onImported={() => setRefreshTick(tick => tick + 1)} />
          ) : null}

          {canManageIngest ? (
            <details>
              <summary>Manage linked accounts</summary>
              <AdminFideLinkPanel
                key={`${player.name}:${player.fide?.id ?? ''}`}
                playerName={player.name}
                initialFideId={player.fide?.id ?? ''}
                onLinked={() => setRefreshTick((value) => value + 1)}
              />
            </details>
          ) : null}

          {player.overall.games === 0 ? (
            <Panel title="No recorded games">
              <div className={styles.emptyResult}>
                {player.fide ? (
                  <>
                    <strong>No recorded games are linked to this FIDE profile yet.</strong>
                    <Muted>
                      Link a Chess.com or Lichess handle or ingest PGN games played by{' '}
                      {player.fide.name ?? player.name} to populate game statistics.
                    </Muted>
                  </>
                ) : (
                  <>
                    <strong>Nobody played a recorded game under this name.</strong>
                    <Muted>
                      A player is the name exactly as a game writes it. <Link to="/chess">Search the players</Link> to
                      find the spelling the games use.
                    </Muted>
                  </>
                )}
              </div>
            </Panel>
          ) : (
            <>
              <div className={styles.statGrid}>
                <StatCard label="Games" value={player.overall.games.toLocaleString()} />
                <StatCard label="Record (W–L–D)" value={recordText(player.overall)} />
                <StatCard label="Score" value={scoreText(player.overall)} />
                <StatCard
                  label="Peak rating"
                  value={player.peak_rating != null ? String(player.peak_rating) : '—'}
                  sub={player.peak_rating != null ? 'highest Elo a game tagged' : 'no rating tags recorded'}
                />
              </div>

              <Panel title="By colour">
                <Table>
                  <thead>
                    <tr>
                      <Th>Side</Th>
                      <Th>Games</Th>
                      <Th>W–L–D</Th>
                      <Th>Score</Th>
                    </tr>
                  </thead>
                  <tbody>
                    <ColourRow side="As White" record={player.as_white} />
                    <ColourRow side="As Black" record={player.as_black} />
                    <ColourRow side="Overall" record={player.overall} />
                  </tbody>
                </Table>
              </Panel>

              {latestGame ? (
                <div id="player-replay" tabIndex={-1}>
                  <Panel title="Latest recorded game">
                    <div className={styles.latestGameHeading}>
                      <div>
                        <strong>{latestGame.white ?? 'unknown'} {latestGame.result ?? 'vs'} {latestGame.black ?? 'unknown'}</strong>
                        <Muted>
                          {[latestGame.date, latestGame.event, latestGame.eco].filter(Boolean).join(' · ') || 'undated'}
                        </Muted>
                      </div>
                      <Link className={styles.playerLink} to={`/chess/games/${latestGame.id}`}>open full game ›</Link>
                    </div>
                    {latestErr ? <ErrorText>{latestErr}</ErrorText> : null}
                    {!latestErr && latest === null ? <LoadingText>Replaying latest game…</LoadingText> : null}
                    {latest ? <GameBoard game={latest} active={!mode} /> : null}
                  </Panel>
                </div>
              ) : null}

              <div id="player-games" tabIndex={-1}>
                <Panel title="Games">
                  {games === null ? <LoadingText>Loading games…</LoadingText> : null}
                  {games && games.length === 0 ? (
                    <Muted>No games on this page.</Muted>
                  ) : null}
                  {games && games.length > 0 ? (
                    <>
                      <Table>
                        <thead>
                          <tr>
                            <Th>Date</Th>
                            <Th>Colour</Th>
                            <Th>Opponent</Th>
                            <Th>Result</Th>
                            <Th>Event</Th>
                            <Th>ECO</Th>
                            <Th title="The deepest named opening this game follows, read from the substrate">Opening</Th>
                          </tr>
                        </thead>
                        <tbody>
                          {games.map((g) => {
                            const bothSides = g.both_sides === true || (g.white != null && g.black != null && g.white === g.black);
                            return (
                            <tr key={`${g.id}-${bothSides ? 'both' : g.as_white ? 'w' : 'b'}`}>
                              <Td>
                                <Link className={styles.playerLink} to={`/chess/games/${g.id}`}>
                                  {g.date ?? 'undated'}
                                </Link>
                              </Td>
                              <Td>{bothSides ? 'White & Black' : g.as_white ? 'White' : 'Black'}</Td>
                              <Td>
                                {g.opponent ? (
                                  <Link className={styles.playerLink} to={playerPath(g.opponent)}>
                                    {g.opponent}
                                  </Link>
                                ) : '—'}
                              </Td>
                              <Td>
                                <OutcomeChip outcome={g.outcome} />{' '}
                                <span className={styles.resultToken}>{g.result ?? ''}</span>
                              </Td>
                              <Td>{g.event ?? '—'}</Td>
                              <Td>{g.eco ?? '—'}</Td>
                              <Td><DeepestOpeningCell id={g.id} openings={deepest} /></Td>
                            </tr>
                            );
                          })}
                        </tbody>
                      </Table>
                      <div className={styles.pager}>
                        <Button variant="ghost" disabled={offset <= 0}
                          onClick={() => movePage(Math.max(0, offset - PAGE))}>‹ Newer</Button>
                        <Muted>
                          {offset + 1}–{offset + games.length} of {player.total.toLocaleString()}
                        </Muted>
                        <Button variant="ghost" disabled={offset + games.length >= player.total}
                          onClick={() => movePage(offset + PAGE)}>Older ›</Button>
                      </div>
                    </>
                  ) : null}
                </Panel>
              </div>

              {player.opponents.length > 0 ? (
                <Panel title="Head to head">
                  <Muted className={styles.lede}>
                    {player.opponents.length < player.opponents_total
                      ? `The ${player.opponents.length.toLocaleString()} most played of ${player.opponents_total.toLocaleString()} opponents. `
                      : 'Opponents, most games first. '}
                    Wins and losses are those of {player.name}.
                  </Muted>
                  <Table>
                    <thead>
                      <tr>
                        <Th>Opponent</Th>
                        <Th>Games</Th>
                        <Th>W–L–D</Th>
                        <Th>Score</Th>
                      </tr>
                    </thead>
                    <tbody>
                      {player.opponents.map((o) => (
                        <tr key={o.name}>
                          <Td>
                            <Link className={styles.playerLink} to={playerPath(o.name)}>{o.name}</Link>
                          </Td>
                          <Td>{o.games.toLocaleString()}</Td>
                          <Td><RecordCell record={o} /></Td>
                          <Td>{scoreText(o)}</Td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                </Panel>
              ) : null}

              {player.ratings.length > 0 ? (
                <Panel title="Source ratings">
                  <Muted className={styles.lede}>
                    Elo as the games tagged it for this player: a spread, not a single number.
                    These are the sources' own ratings; Laplace assigns a player none.
                  </Muted>
                  <Table>
                    <thead>
                      <tr><Th>Rating</Th><Th>Games</Th></tr>
                    </thead>
                    <tbody>
                      {player.ratings.map((r) => (
                        <tr key={r.rating}>
                          <Td>{r.rating}</Td>
                          <Td>{r.games.toLocaleString()}</Td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                </Panel>
              ) : null}
            </>
          )}
        </Stack>
      </div>
    </Stack>
  );
}

function ColourRow({ side, record }: { side: string; record: ChessRecord }) {
  return (
    <tr>
      <Td>{side}</Td>
      <Td>{record.games.toLocaleString()}</Td>
      <Td><RecordCell record={record} /></Td>
      <Td>{scoreText(record)}</Td>
    </tr>
  );
}

function FideProfilePanel({
  fide,
  aliases,
  currentName, canImport, onImported,
}: {
  fide: ChessFideProfile;
  aliases: ChessPlayerAlias[];
  currentName: string;
  canImport: boolean;
  onImported: () => void;
}) {
  const accounts = aliases.flatMap(({kind,name}) =>
    (kind === 'chesscom' || kind === 'lichess') && name ? [{site:kind, user:name}] : []);
  const jobs = useImportJobs(canImport && accounts.length > 0);
  return (
    <Panel title="FIDE Profile">
      <div className={styles.fidePanelBody}>
        <div className={styles.fideIdentityRow}>
          {fide.title ? <span className={styles.titleBadge}>{fide.title}</span> : null}
          <strong>{fide.name ?? `FIDE ${fide.id}`}</strong>
          <span className={styles.fideIdTag}>ID {fide.id}</span>
          {fide.federation ? <span className={styles.fideMetaChip}>{fide.federation}</span> : null}
          {fide.birth_year != null ? <span className={styles.fideMetaChip}>Born {fide.birth_year}</span> : null}
        </div>

        <div className={styles.statGrid}>
          <StatCard label="Standard" value={fide.standard != null ? String(fide.standard) : '—'} />
          <StatCard label="Rapid" value={fide.rapid != null ? String(fide.rapid) : '—'} />
          <StatCard label="Blitz" value={fide.blitz != null ? String(fide.blitz) : '—'} />
        </div>

        {aliases.length > 0 ? (
          <div className={styles.fideAliases}>
            <Muted>Linked identities</Muted>
            <ul className={styles.aliasList}>
              {aliases.map((alias) => (
                <li key={`${alias.kind}:${alias.name}`}>
                  <Link
                    className={styles.aliasChip}
                    data-current={alias.name === currentName ? 'true' : undefined}
                    to={playerPath(alias.name)}
                  >
                    <span className={styles.aliasKind}>{aliasKindLabel(alias.kind)}</span>
                    <span>{alias.name}</span>
                    <span className={styles.aliasGames}>{alias.games.toLocaleString()}</span>
                  </Link>
                </li>
              ))}
            </ul>
            {canImport && accounts.length > 0 && <>
              <ReadStatus label="Account imports" resource={jobs} />
              <LinkedGameImport fideId={fide.id} accounts={accounts} jobs={jobs} onComplete={onImported} />
            </>}
          </div>
        ) : null}
      </div>
    </Panel>
  );
}

function AdminFideLinkPanel({
  playerName,
  initialFideId,
  onLinked,
}: {
  playerName: string;
  initialFideId: string;
  onLinked: () => void;
}) {
  const [fideId, setFideId] = useState(initialFideId);
  const [provider, setProvider] = useState<'chesscom' | 'lichess' | 'fide'>('chesscom');
  const [username, setUsername] = useState(playerName);
  const [fideQuery, setFideQuery] = useState(playerName.replace(/[_-]+/g, ' '));
  const [fideMatches, setFideMatches] = useState<FideSearchCandidate[]>([]);
  const [searchingFide, setSearchingFide] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [receipt, setReceipt] = useState<ChessFideLinkReceipt | null>(null);

  async function handleFideSearch() {
    const q = fideQuery.trim();
    if (q.length < 2) {
      setError('Enter at least 2 characters to search official FIDE records.');
      return;
    }
    setError(null);
    setSearchingFide(true);
    try {
      const res = await searchFidePlayers(q, 12);
      setFideMatches(res.items);
      if (res.items.length === 0) setError(`No official FIDE players matched "${q}".`);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setSearchingFide(false);
    }
  }

  async function handleSubmit(event: React.FormEvent) {
    event.preventDefault();
    setError(null);
    setReceipt(null);
    const trimmedFide = fideId.trim();
    const trimmedUser = username.trim();
    if (!/^\d{4,12}$/.test(trimmedFide)) {
      setError('FIDE ID must be 4 to 12 digits.');
      return;
    }
    if (!trimmedUser) {
      setError('Username is required.');
      return;
    }
    setBusy(true);
    try {
      const saved = await linkChessPlayerFide({
        fide_id: trimmedFide,
        provider,
        username: trimmedUser,
      });
      setReceipt(saved);
      onLinked();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Panel title="Link to FIDE ID (Admin)">
      <form className={styles.fideLinkForm} onSubmit={(e) => void handleSubmit(e)}>
        <Muted className={styles.lede}>
          Admin curated corpus operation (<code>AcademicCurated</code>, witness <code>Laplace Curated Chess</code>).
          Search the official FIDE database below to auto-fill FIDE ID and linked handles.
        </Muted>
        <div className={styles.fideSearchRow}>
          <label className={styles.filterField}>
            <span>Search official FIDE roster</span>
            <Input
              value={fideQuery}
              onChange={(e) => setFideQuery(e.target.value)}
              placeholder="Carlsen, Magnus or 1503014"
              disabled={searchingFide || busy}
              onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); void handleFideSearch(); } }}
            />
          </label>
          <Button type="button" variant="ghost" loading={searchingFide} disabled={searchingFide || busy} onClick={() => void handleFideSearch()}>
            Search FIDE
          </Button>
        </div>
        {fideMatches.length > 0 ? (
          <div className={styles.fideCandidates}>
            {fideMatches.map((cand) => (
              <button
                key={cand.fide_id}
                type="button"
                className={styles.fideCandidateBtn}
                onClick={() => {
                  setFideId(cand.fide_id);
                  if (provider === 'chesscom' && cand.chesscom && !username) setUsername(cand.chesscom);
                  if (provider === 'lichess' && cand.lichess && !username) setUsername(cand.lichess);
                  setFideMatches([]);
                }}
              >
                <span>
                  {cand.title ? <strong>{cand.title} </strong> : null}
                  <strong>{cand.name}</strong> ({cand.federation ?? '—'}) · ID {cand.fide_id}
                </span>
                <Muted>
                  {[
                    cand.standard ? `Std ${cand.standard}` : null,
                    cand.chesscom ? `Chess.com: ${cand.chesscom}` : null,
                    cand.lichess ? `Lichess: ${cand.lichess}` : null,
                  ].filter(Boolean).join(' · ') || 'select'}
                </Muted>
              </button>
            ))}
          </div>
        ) : null}
        <div className={styles.fideLinkFields}>
          <label className={styles.filterField}>
            <span>FIDE ID</span>
            <Input
              value={fideId}
              onChange={(e) => setFideId(e.target.value)}
              placeholder="1503014"
              inputMode="numeric"
              maxLength={12}
              disabled={busy}
            />
          </label>
          <label className={styles.filterField}>
            <span>Provider</span>
            <Select
              value={provider}
              onChange={(e) => setProvider(e.target.value as 'chesscom' | 'lichess' | 'fide')}
              disabled={busy}
            >
              <option value="chesscom">Chess.com</option>
              <option value="lichess">Lichess</option>
              <option value="fide">FIDE alias</option>
            </Select>
          </label>
          <label className={styles.filterField}>
            <span>Username / alias</span>
            <Input
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              placeholder={playerName}
              maxLength={256}
              disabled={busy}
            />
          </label>
          <Button type="submit" loading={busy} disabled={busy}>
            Save &amp; witness link
          </Button>
        </div>
        {error ? <ErrorText role="alert">{error}</ErrorText> : null}
        {receipt ? (
          <Alert variant="success">
            Linked FIDE <strong>{receipt.fide_id}</strong> ↔ <strong>{receipt.provider}:{receipt.username}</strong>{' '}
            (witnessed by {receipt.witness} at {receipt.trust_class}).
          </Alert>
        ) : null}
      </form>
    </Panel>
  );
}
