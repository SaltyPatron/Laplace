import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { Alert, Badge, Button, Muted, Panel, ReadStatus, Select, Stack, Table, Td, Th, useReadResource } from '@ui';
import { ResultWorkspace } from '../../ui/composites/ResultWorkspace/ResultWorkspace';
import { captureRows } from '../../ui/lib/resultRows';
import { StatCard } from '../../explore/components/StatCard';
import { chessPlayerAudit, playerPath } from './api';
import type { ChessAuditedGameRow, ChessPhaseStats } from './types';
import styles from './ChessDb.module.css';

const LENS_META: Record<string, { title: string; badge: string }> = {
  masterpiece: { title: 'Complete Masterpiece', badge: 'Multi-Plane Balance' },
  cleanest_attack: { title: 'Tactical Brilliancy & Dominance', badge: 'Plane 2 · Sacrifices & Craft' },
  greatest_comeback: { title: 'Greatest Fighting Comeback', badge: 'Plane 2 · Resilience' },
  finest_endgame: { title: 'Finest Endgame & Syzygy', badge: 'Plane 4 · Tablebase' },
  most_original: { title: 'Highest Substrate Originality', badge: 'Plane 2 · GIN Salience' },
  gm_twin: { title: 'Closest Grandmaster Twin', badge: 'Plane 3 · 4D B⁴ Curve' },
};

type SortKey = 'mutual' | 'blunders' | 'opp_elo' | 'craft' | 'punish' | 'comeback' | 'endgame' | 'salience';
const modes = {
  signatures: 'Best & Signature Games',
  repertoire: 'Opening Repertoire',
  style: '4D Style & GM Kinship',
  corpus: 'Cross-Corpus',
};
export type AuditTab = keyof typeof modes;
export function isAuditTab(tab: string | null): tab is AuditTab {
  return tab !== null && Object.hasOwn(modes, tab);
}

const RANKED_ROWS = 60;

function WaitingTime() {
  const [start] = useState(() => performance.now());
  const [elapsed, setElapsed] = useState(0);
  useEffect(() => {
    const timer = window.setInterval(() => setElapsed(Math.floor((performance.now() - start) / 1000)), 1000);
    return () => window.clearInterval(timer);
  }, [start]);
  return <Muted>Waiting {elapsed}s. Stopping the wait or leaving this player may leave the calculation running on the server.</Muted>;
}

function pct(rate: number): string {
  return `${(rate * 100).toFixed(1)}%`;
}

export function PlayerAuditPanel({ playerName, recorded, revision, tab, setTab }: {
  playerName: string;
  recorded: number;
  revision: number;
  tab: AuditTab;
  setTab: (mode: AuditTab) => void;
}) {
  const [sortBy, setSortBy] = useState<SortKey>('mutual');
  const [paretoOnly, setParetoOnly] = useState(false);
  const [colorFilter, setColorFilter] = useState<'all' | 'white' | 'black'>('all');
  const [speedFilter, setSpeedFilter] = useState<string>('all');
  const [minPlies, setMinPlies] = useState<number>(0);
  const [repSide, setRepSide] = useState<'all' | 'white' | 'black'>('all');
  const [repKind, setRepKind] = useState<'all' | 'book' | 'system'>('all');

  const audit = useReadResource({
    key: JSON.stringify(['chess-player-audit', playerName, recorded, revision, RANKED_ROWS]),
    staleMs: 30_000,
    read: (signal) => chessPlayerAudit(playerName, RANKED_ROWS, { signal }),
  });

  const availableSpeeds = useMemo(() => {
    if (!audit.data) return [];
    const set = new Set<string>();
    for (const g of audit.data.candidates) {
      if (g.speed) set.add(g.speed);
    }
    return Array.from(set).sort();
  }, [audit.data]);

  const rows = useMemo(() => {
    const src = audit.data
      ? (paretoOnly ? audit.data.pareto_frontier : audit.data.candidates)
      : [];
    const filtered = src.filter((g) => {
      if (colorFilter === 'white' && !g.as_white) return false;
      if (colorFilter === 'black' && g.as_white) return false;
      if (speedFilter !== 'all' && g.speed !== speedFilter) return false;
      if (minPlies > 0 && g.plies < minPlies) return false;
      return true;
    });
    filtered.sort((a, b) => {
      switch (sortBy) {
        case 'blunders':
          return (a.self_blunder_rate ?? a.self_hanging_rate) - (b.self_blunder_rate ?? b.self_hanging_rate)
            || a.self_hanging_rate - b.self_hanging_rate;
        case 'opp_elo':
          return b.opp_elo - a.opp_elo || (a.self_blunder_rate ?? a.self_hanging_rate) - (b.self_blunder_rate ?? b.self_hanging_rate);
        case 'craft':
          return (b.craft_density + (b.self_sacrifices ?? 0) * 0.4) - (a.craft_density + (a.self_sacrifices ?? 0) * 0.4);
        case 'punish':
          return (b.punish_rate ?? 0) - (a.punish_rate ?? 0) || b.opp_hanging_left - a.opp_hanging_left;
        case 'comeback':
          return b.plies_down_material - a.plies_down_material || (a.self_blunder_rate ?? a.self_hanging_rate) - (b.self_blunder_rate ?? b.self_hanging_rate);
        case 'endgame':
          return b.syzygy_plies - a.syzygy_plies || b.endgame_plies - a.endgame_plies;
        case 'salience':
          return (b.mean_salience_bits ?? 0) - (a.mean_salience_bits ?? 0);
        case 'mutual':
        default: {
          const sa = (a.self_blunder_rate ?? a.self_hanging_rate) * 2.2 + a.self_hanging_rate * 0.5 + a.opp_hanging_rate * 0.5;
          const sb = (b.self_blunder_rate ?? b.self_hanging_rate) * 2.2 + b.self_hanging_rate * 0.5 + b.opp_hanging_rate * 0.5;
          return sa - sb || b.opp_elo - a.opp_elo;
        }
      }
    });
    return filtered;
  }, [audit.data, sortBy, paretoOnly, colorFilter, speedFilter, minPlies]);

  const repRows = useMemo(() => {
    const src = audit.data?.repertoire ?? [];
    return src.filter((r) => {
      if (repSide === 'white' && !r.as_white) return false;
      if (repSide === 'black' && r.as_white) return false;
      if (repKind === 'system' && !r.is_system) return false;
      if (repKind === 'book' && r.is_system) return false;
      return true;
    });
  }, [audit.data, repSide, repKind]);

  const openings = useMemo(() => captureRows(repRows,
    'Opening families and partial-board systems by side returned by career analysis.',
    { player: playerName, side: repSide, kind: repKind }),
    [playerName, repRows, repSide, repKind]);
  const coverage = audit.data?.coverage;
  const profile = audit.data?.corpus_profile;

  return (
    <Panel title="Career analysis">
      <Stack gap={3}>
        <div className={styles.auditControls} role="group" aria-label="Analysis views">
          {(Object.keys(modes) as AuditTab[]).map(mode => (
            <Button key={mode} variant={tab === mode ? 'primary' : 'ghost'}
              aria-pressed={tab === mode} onClick={() => setTab(mode)}>{modes[mode]}</Button>
          ))}
        </div>
        <Muted>
          {playerName} · {recorded.toLocaleString()} games on this profile. Each ranked list requests up to {RANKED_ROWS} wins.
          {' '}Sorting and filters apply to the returned lists.
        </Muted>
        <ReadStatus label="career analysis" resource={audit} />
        {audit.busy && <WaitingTime />}
        {audit.status === 'cancelled' && <Muted>Server cancellation is unconfirmed.</Muted>}
        {profile && (!coverage || coverage.recorded !== recorded || profile.total_games !== recorded) && (
          <Alert>Analysis reports {profile.total_games.toLocaleString()} games. Full coverage of the current profile is unverified.</Alert>
        )}
        {coverage && profile && (
          <div>
            <strong>{coverage.evaluated.toLocaleString()} of {coverage.recorded.toLocaleString()} games evaluated</strong>
            <Muted>
              {profile.wins.toLocaleString()} wins · {profile.losses.toLocaleString()} losses · {profile.draws.toLocaleString()} draws · {coverage.unscored.toLocaleString()} unscored
            </Muted>
            <details>
              <summary>What counts toward each result?</summary>
              <p>{coverage.invalid_ids} games lacked valid identifiers and {coverage.missing_paths} lacked a playable line.
                {' '}{coverage.incomplete_masks} had gaps in move data. Rates use {coverage.rate_games.toLocaleString()} games with moves from both sides.
                {' '}Style uses {profile.style_4d?.games_mapped.toLocaleString() ?? 'an unreported number of'} mapped lines.</p>
              {coverage.missing_path_games.length > 0 && (
                <ul>
                  {coverage.missing_path_games.map(game => (
                    <li key={game.id}>
                      <Link className={styles.playerLink} title={game.id} to={`/chess/games/${game.id}`}>Inspect game {game.id.slice(0, 12)}…</Link>
                    </li>
                  ))}
                </ul>
              )}
              <p>Of {coverage.evaluated_wins.toLocaleString()} evaluated wins, {coverage.short_wins} were short,
                {' '}{profile.untimed_wins} untimed and {profile.flag_while_down_wins} won on time while behind. These groups can overlap.
                {' '}{profile.used_timed_filter ? 'Ranking requires a competitive timed win.' : 'Untimed wins are allowed when no competitive timed wins qualify.'}</p>
              <p>{coverage.eligible.toLocaleString()} wins qualified, including {coverage.frontier.toLocaleString()} on the Pareto frontier.
                {' '}Originality uses a shortlist of {coverage.shortlisted}. Individual twin searches cover {coverage.twin_probes} of these games. The repertoire includes {coverage.repertoire_rows} opening and side combinations.</p>
            </details>
          </div>
        )}

        {audit.data ? (
          <>
            <div className={styles.statGrid}>
              <StatCard
                label="Competitive wins"
                value={audit.data.corpus_profile.competitive_wins.toLocaleString()}
                sub={`of ${audit.data.corpus_profile.wins.toLocaleString()} wins (${audit.data.corpus_profile.untimed_wins} untimed · ${audit.data.corpus_profile.flag_while_down_wins} flag-while-down)`}
              />
              <StatCard
                label="Verified blunder rate"
                value={pct(audit.data.corpus_profile.avg_self_blunder_rate ?? audit.data.corpus_profile.avg_self_hanging_rate)}
                sub={`raw hang ${pct(audit.data.corpus_profile.avg_self_hanging_rate)} vs opp ${pct(audit.data.corpus_profile.avg_opp_hanging_rate)} · avg ${audit.data.corpus_profile.avg_plies.toFixed(0)}p`}
              />
              <StatCard
                label="Tactical alertness"
                value={pct(audit.data.corpus_profile.career_punish_rate ?? 0)}
                sub={`punished opp hangs · ${(audit.data.corpus_profile.verified_sacrifices ?? 0).toLocaleString()} forcing sacs · ${audit.data.corpus_profile.checkmate_wins} mates`}
              />
              <StatCard
                label="Endgame & motifs"
                value={`${audit.data.corpus_profile.syzygy_games.toLocaleString()} Syzygy`}
                sub={`forks ${audit.data.corpus_profile.motifs.forks.toLocaleString()} · pins ${audit.data.corpus_profile.motifs.pins.toLocaleString()} · ${audit.data.corpus_profile.comeback_wins} comebacks`}
              />
            </div>

            {audit.data.corpus_profile.phase_discipline ? (
              <div className={styles.phaseStrip}>
                <PhaseCard label="Opening" stats={audit.data.corpus_profile.phase_discipline.opening} />
                <PhaseCard label="Middlegame" stats={audit.data.corpus_profile.phase_discipline.middlegame} />
                <PhaseCard label="Endgame / Syzygy" stats={audit.data.corpus_profile.phase_discipline.endgame} />
              </div>
            ) : null}

            {audit.data.notable_caveats.length > 0 ? (
              <Stack gap={2}>
                {audit.data.notable_caveats.map((cav) => (
                  <Alert key={`${cav.id}:${cav.lens}`}>
                    <strong>Why single-metric rankings mislead:</strong> {cav.reason}{' '}
                    <Link className={styles.playerLink} to={`/chess/games/${cav.id}`}>inspect game ›</Link>
                  </Alert>
                ))}
              </Stack>
            ) : null}

            {tab === 'signatures' ? (
              <Stack gap={3}>
                {audit.data.signature_games.length > 0 ? (
                  <div className={styles.auditLensGrid}>
                    {audit.data.signature_games.map((g) => (
                      <SignatureGameCard key={`${g.lens}:${g.id}`} game={g} />
                    ))}
                  </div>
                ) : (
                  <Muted>No eligible wins found for signature-game lenses yet.</Muted>
                )}

                <Stack gap={2}>
                  <div className={styles.auditToolbar}>
                    <strong>
                      {paretoOnly
                        ? `Pareto Frontier (${rows.length} of ${audit.data.pareto_frontier.length} returned${coverage ? `, ${coverage.frontier} total` : ''})`
                        : `Candidate wins (${rows.length} of ${audit.data.candidates.length} returned${coverage ? `, ${coverage.eligible} eligible` : ''})`}
                    </strong>
                    <div className={styles.auditFilterBar}>
                      <Select
                        aria-label="Filter by colour"
                        value={colorFilter}
                        onChange={(e) => setColorFilter(e.target.value as 'all' | 'white' | 'black')}
                      >
                        <option value="all">Both colours</option>
                        <option value="white">As White</option>
                        <option value="black">As Black</option>
                      </Select>
                      {availableSpeeds.length > 1 ? (
                        <Select
                          aria-label="Filter by speed"
                          value={speedFilter}
                          onChange={(e) => setSpeedFilter(e.target.value)}
                        >
                          <option value="all">All speeds</option>
                          {availableSpeeds.map((sp) => (
                            <option key={sp} value={sp}>{sp}</option>
                          ))}
                        </Select>
                      ) : null}
                      <Select
                        aria-label="Minimum plies"
                        value={String(minPlies)}
                        onChange={(e) => setMinPlies(Number(e.target.value))}
                      >
                        <option value="0">Any length</option>
                        <option value="30">30+ plies</option>
                        <option value="50">50+ plies</option>
                        <option value="80">80+ plies</option>
                      </Select>
                      <Button
                        variant={paretoOnly ? 'primary' : 'ghost'}
                        onClick={() => setParetoOnly((v) => !v)}
                      >
                        {paretoOnly ? 'Pareto only ✓' : `Pareto frontier (${audit.data.pareto_frontier.length})`}
                      </Button>
                    </div>
                    <div className={styles.auditControls}>
                      {([
                        ['mutual', 'Multi-plane'],
                        ['blunders', 'Fewest blunders'],
                        ['opp_elo', 'Opp Elo'],
                        ['craft', 'Craft & sacs'],
                        ['punish', 'Punish %'],
                        ['comeback', 'Comeback'],
                        ['endgame', 'Endgame / TB'],
                        ['salience', 'Originality'],
                      ] as [SortKey, string][]).map(([key, label]) => (
                        <Button
                          key={key}
                          variant={sortBy === key ? 'primary' : 'ghost'}
                          onClick={() => setSortBy(key)}
                        >
                          {label}
                        </Button>
                      ))}
                    </div>
                  </div>

                  {rows.length === 0 ? (
                    <Muted>No audited wins match the current filters.</Muted>
                  ) : (
                    <Table>
                      <thead>
                        <tr>
                          <Th>Game &amp; Opening</Th>
                          <Th>Opp Elo</Th>
                          <Th>Finish</Th>
                          <Th>Plies</Th>
                          <Th title="Verified uncompensated blunders (excludes forcing sacrifices)">Blunders</Th>
                          <Th title="Fraction of your moves leaving a piece hanging / opponent hangs punished">Hang / Punish</Th>
                          <Th title="Active tactical/positional craft signals & verified sacrifices">Craft / Sacs</Th>
                          <Th title="Plies spent trailing in material before winning">Down</Th>
                          <Th title="Endgame / Syzygy <=7-piece plies">EG / TB</Th>
                          <Th title="Mean substrate self-information in bits">Novelty</Th>
                        </tr>
                      </thead>
                      <tbody>
                        {rows.map((g) => (
                          <tr key={g.id}>
                            <Td>
                              <Link className={styles.playerLink} to={`/chess/games/${g.id}`}>
                                {g.as_white ? 'W' : 'B'} vs {g.opponent || 'unknown'}
                              </Link>
                              <div className={styles.auditSubRow}>
                                {g.date ?? 'undated'} · {g.opening_name ?? g.eco ?? '—'}{' '}
                                {g.opening_is_system ? <Badge>System</Badge> : null}{' '}
                                {g.pareto ? <Badge>Pareto</Badge> : null}
                              </div>
                            </Td>
                            <Td>{g.opp_elo > 0 ? g.opp_elo : '—'}</Td>
                            <Td>{g.termination ?? g.result}</Td>
                            <Td>{g.plies}</Td>
                            <Td>
                              {g.self_blunders ?? g.self_hanging_left} ({pct(g.self_blunder_rate ?? g.self_hanging_rate)})
                            </Td>
                            <Td>
                              {pct(g.self_hanging_rate)} / {g.opp_hanging_left > 0 ? pct(g.punish_rate ?? 0) : '—'}
                            </Td>
                            <Td>
                              {g.craft_count} ({g.craft_density.toFixed(2)}/m)
                              {(g.self_sacrifices ?? 0) > 0 ? <> · <Badge>{g.self_sacrifices} sac</Badge></> : null}
                            </Td>
                            <Td>{g.wire_to_wire ? '0 (W2W)' : g.plies_down_material}</Td>
                            <Td>{g.endgame_plies} / {g.syzygy_plies}</Td>
                            <Td>
                              {g.mean_salience_bits != null
                                ? `${g.mean_salience_bits.toFixed(1)}b (p${g.novelty_ply ?? '—'})`
                                : '—'}
                            </Td>
                          </tr>
                        ))}
                      </tbody>
                    </Table>
                  )}
                </Stack>
              </Stack>
            ) : null}

            {tab === 'repertoire' ? (
              <Stack gap={2}>
                <div className={styles.auditToolbar}>
                  <div className={styles.auditControls} role="group" aria-label="Filter repertoire by side">
                    <Button variant={repSide === 'all' ? 'primary' : 'ghost'} onClick={() => setRepSide('all')}>All sides</Button>
                    <Button variant={repSide === 'white' ? 'primary' : 'ghost'} onClick={() => setRepSide('white')}>As White</Button>
                    <Button variant={repSide === 'black' ? 'primary' : 'ghost'} onClick={() => setRepSide('black')}>As Black</Button>
                  </div>
                  <div className={styles.auditControls} role="group" aria-label="Filter repertoire by opening kind">
                    <Button variant={repKind === 'all' ? 'primary' : 'ghost'} onClick={() => setRepKind('all')}>All types</Button>
                    <Button variant={repKind === 'book' ? 'primary' : 'ghost'} onClick={() => setRepKind('book')}>ECO lines</Button>
                    <Button variant={repKind === 'system' ? 'primary' : 'ghost'} onClick={() => setRepKind('system')}>Systems</Button>
                  </div>
                </div>
                {repRows.length === 0 ? (
                  <Muted>No matching opening book lines or partial-board systems found across recorded games.</Muted>
                ) : (
                  <ResultWorkspace compact selectable={false} label="Opening families"
                    scopeKey={JSON.stringify([playerName, repSide, repKind])} snapshot={openings}
                    columns={[
                      { key: 'as_white', label: 'Side', render: r => <Badge>{r.as_white ? 'White' : 'Black'}</Badge> },
                      { key: 'name', label: 'Opening / System', render: r => (
                        <>
                          <strong>{r.eco ? `${r.eco} · ` : ''}{r.name}</strong>
                          {r.is_system ? <> <Badge>System</Badge></> : null}
                        </>
                      ) },
                      { key: 'games', label: 'Games' },
                      { key: 'wins', label: 'Wins' },
                      { key: 'draws', label: 'Draws' },
                      { key: 'losses', label: 'Losses' },
                      { key: 'score', label: 'Score', render: r => r.wins + r.draws + r.losses > 0 ? pct(r.score) : '—' },
                      { key: 'avg_opp_elo', label: 'Avg opp Elo', render: r => r.avg_opp_elo > 0 ? r.avg_opp_elo : '—' },
                      { key: 'avg_blunder_rate', label: 'Blunder %', render: r => pct(r.avg_blunder_rate) },
                      { key: 'avg_book_plies', label: 'Avg book', render: r => r.avg_book_plies.toFixed(1) + 'p' },
                      { key: 'best_game', label: 'Best game', render: r => r.best_game ? (
                        <Link className={styles.playerLink} to={`/chess/games/${r.best_game.id}`}>
                          vs {r.best_game.opponent} ({r.best_game.opp_elo || '—'}) ›
                        </Link>
                      ) : '—' },
                    ]} />
                )}
              </Stack>
            ) : null}

            {tab === 'style' ? (
              <Stack gap={3}>
                {audit.data.corpus_profile.style_4d ? (
                  <div className={styles.statGrid}>
                    <StatCard
                      label="4D B⁴ Games Mapped"
                      value={audit.data.corpus_profile.style_4d.games_mapped.toLocaleString()}
                      sub="Exact integer centroids on B⁴"
                    />
                    <StatCard
                      label="Win vs Loss 4D Separation"
                      value={audit.data.corpus_profile.style_4d.win_loss_separation.toFixed(5)}
                      sub="4D distance between winning & losing trajectory centroids"
                    />
                    <StatCard
                      label="4D Style Dispersion"
                      value={audit.data.corpus_profile.style_4d.dispersion.toFixed(5)}
                      sub="Mean 4D spread around your career centroid (versatility)"
                    />
                  </div>
                ) : null}
                <Muted>
                  Grandmaster and corpus games whose 4D B⁴ trajectory sits closest to your <strong>winning career style centroid</strong>{' '}
                  via Plane 3 GiST k-NN nomination (form similarity, never semantic assertion):
                </Muted>
                {(audit.data.career_style_twins?.length ?? 0) === 0 ? (
                  <Muted>No nearby career 4D style twins found yet.</Muted>
                ) : (
                  <Table>
                    <thead>
                      <tr>
                        <Th>Kinship Game</Th>
                        <Th>Elos</Th>
                        <Th>Result</Th>
                        <Th>ECO</Th>
                        <Th>Plies</Th>
                        <Th>4D Geodesic</Th>
                      </tr>
                    </thead>
                    <tbody>
                      {audit.data.career_style_twins!.map((t) => (
                        <tr key={t.id}>
                          <Td>
                            <Link className={styles.playerLink} to={`/chess/games/${t.id}`}>
                              {t.white} vs {t.black}
                            </Link>{' '}
                            {t.titled ? <Badge>GM / Titled</Badge> : null}
                          </Td>
                          <Td>{t.white_elo || '—'} / {t.black_elo || '—'}</Td>
                          <Td>{t.result}</Td>
                          <Td>{t.eco ?? '—'}</Td>
                          <Td>{t.plies}</Td>
                          <Td>{t.geodesic_4d.toFixed(5)}</Td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                )}
              </Stack>
            ) : null}

            {tab === 'corpus' ? (
              <Stack gap={2}>
                <Muted>
                  Exact attested non-chess &amp; reference testimony sharing the same BLAKE3 content handles as your top
                  openings and dominant tactical motifs across all ingested witnesses:
                </Muted>
                {(audit.data.cross_corpus?.length ?? 0) === 0 ? (
                  <Muted>No cross-corpus testimony matched yet.</Muted>
                ) : (
                  <Table>
                    <thead>
                      <tr>
                        <Th>Observed Concept</Th>
                        <Th>Relation</Th>
                        <Th>Witness</Th>
                        <Th>Attested Testimony</Th>
                      </tr>
                    </thead>
                    <tbody>
                      {audit.data.cross_corpus!.map((b, idx) => (
                        <tr key={`${b.claim_id}:${idx}`}>
                          <Td><strong>{b.term}</strong></Td>
                          <Td><Badge>{b.relation}</Badge></Td>
                          <Td>{b.witness}</Td>
                          <Td>
                            {b.text}{' '}
                            <Link className={styles.playerLink} to={`/explore/entity/${b.claim_id}`}>claim ›</Link>
                          </Td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                )}
              </Stack>
            ) : null}
          </>
        ) : null}
      </Stack>
    </Panel>
  );
}

function PhaseCard({ label, stats }: { label: string; stats: ChessPhaseStats }) {
  return (
    <div className={styles.phaseCard}>
      <div className={styles.phaseHead}>
        <strong>{label}</strong>
        <Muted>{stats.moves.toLocaleString()} moves</Muted>
      </div>
      <div className={styles.phaseMetrics}>
        <span>Blunder: <strong>{pct(stats.blunder_rate)}</strong></span>
        <span>Hang: {pct(stats.hanging_rate)}</span>
        <span>Craft: {stats.craft_density.toFixed(2)}/m</span>
      </div>
    </div>
  );
}

function SignatureGameCard({ game }: { game: ChessAuditedGameRow }) {
  const meta = (game.lens && LENS_META[game.lens]) || { title: game.lens ?? 'Signature Game', badge: 'Pareto' };
  return (
    <article className={styles.auditLensCard}>
      <div className={styles.auditLensHead}>
        <strong>{meta.title}</strong>
        <Badge>{meta.badge}</Badge>
      </div>
      <div className={styles.auditLensMatchup}>
        <Link className={styles.playerLink} to={`/chess/games/${game.id}`}>
          {game.white} {game.result} {game.black}
        </Link>
        <Muted>
          {[game.date, game.opening_name ?? game.eco, game.speed, game.termination, game.opp_elo > 0 ? `Opp ${game.opp_elo}` : null]
            .filter(Boolean)
            .join(' · ')}
        </Muted>
      </div>
      {game.reason ? <p className={styles.auditLensReason}>{game.reason}</p> : null}
      <div className={styles.auditChipRow}>
        <Badge>Blunders: {game.self_blunders ?? game.self_hanging_left} ({pct(game.self_blunder_rate ?? game.self_hanging_rate)})</Badge>
        {(game.self_sacrifices ?? 0) > 0 ? <Badge>{game.self_sacrifices} forcing sac</Badge> : null}
        <Badge>Craft: {game.craft_count}</Badge>
        {game.mean_salience_bits != null ? <Badge>{game.mean_salience_bits.toFixed(1)} bits</Badge> : null}
        {game.gm_twin ? (
          <Link className={styles.playerLink} to={`/chess/games/${game.gm_twin.id}`}>
            4D Twin: {game.gm_twin.white} vs {game.gm_twin.black} ({game.gm_twin.frechet_4d.toFixed(4)}) ›
          </Link>
        ) : null}
      </div>
      <div className={styles.auditLensFooter}>
        <Link className={styles.playerLink} to={`/chess/games/${game.id}`}>Open 4-plane game audit ›</Link>
        {game.opponent ? <Link className={styles.playerLink} to={playerPath(game.opponent)}>Opponent ›</Link> : null}
      </div>
    </article>
  );
}
