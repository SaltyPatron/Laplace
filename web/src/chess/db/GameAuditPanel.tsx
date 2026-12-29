import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Alert, Badge, Button, ErrorText, LoadingText, Muted, Panel, Stack, Table, Td, Th, useReadResource } from '@ui';
import { StatCard } from '../../explore/components/StatCard';
import { chessGameAudit, playerPath } from './api';
import type { ChessAuditPly, ChessSideMotifs } from './types';
import styles from './ChessDb.module.css';

function pct(r: number): string {
  return `${(r * 100).toFixed(1)}%`;
}

function fmtDs(ds: number): string {
  if (ds < 0) return '—';
  return `${(ds / 10).toFixed(1)}s`;
}

function wdlLabel(wdl: number): string {
  if (wdl >= 2) return 'Win';
  if (wdl === 1) return 'Cursed Win';
  if (wdl === 0) return 'Draw';
  if (wdl === -1) return 'Blessed Loss';
  return 'Loss';
}

const MOTIF_ROWS: { key: keyof ChessSideMotifs; label: string }[] = [
  { key: 'forks', label: 'Forks' },
  { key: 'pins', label: 'Pins' },
  { key: 'skewers', label: 'Skewers' },
  { key: 'discovered_attacks', label: 'Discovered attacks' },
  { key: 'checks', label: 'Checks delivered' },
  { key: 'king_ring_attacks', label: 'King-ring attacks' },
  { key: 'back_rank_threats', label: 'Back-rank threats' },
  { key: 'passed_pawn_plies', label: 'Passed-pawn plies' },
  { key: 'seventh_rank_rook_plies', label: 'Rook on 7th rank' },
  { key: 'open_file_rook_plies', label: 'Rook on open file' },
  { key: 'bishop_pair_plies', label: 'Bishop pair plies' },
  { key: 'connected_rooks_plies', label: 'Connected rooks' },
  { key: 'king_exposed_plies', label: 'Own king exposed' },
];

export function GameAuditPanel({
  gameId,
  onSelectPly,
}: {
  gameId: string;
  onSelectPly?: (ply: number) => void;
}) {
  const [requested, setRequested] = useState(false);

  useEffect(() => {
    setRequested(false);
  }, [gameId]);

  const audit = useReadResource({
    key: JSON.stringify(['chess-game-audit', gameId]),
    enabled: requested,
    read: (signal) => chessGameAudit(gameId, { signal }),
  });

  if (!requested) {
    return (
      <Panel title="Four-Plane Game Audit">
        <Stack gap={2}>
          <Muted>
            Compute 256-bit structural masks, GIN salience novelty, Syzygy tablebase probes, 4D B⁴ trajectory twins, and cross-corpus links for this game.
          </Muted>
          <div>
            <Button type="button" onClick={() => setRequested(true)}>Run four-plane audit</Button>
          </div>
        </Stack>
      </Panel>
    );
  }

  if (audit.error) {
    return (
      <Panel title="Four-Plane Game Audit">
        <ErrorText>{audit.error.message}</ErrorText>
      </Panel>
    );
  }
  if (!audit.data) {
    return (
      <Panel title="Four-Plane Game Audit">
        <LoadingText>Computing structural masks, GIN salience, Syzygy probes, 4D twins, and cross-corpus links…</LoadingText>
      </Panel>
    );
  }

  const { summary, plies, twins, cross_corpus } = audit.data;
  const maxStep = Math.max(0.001, ...plies.map((p) => p.step_4d));
  const maxBits = Math.max(1, ...plies.map((p) => p.salience_bits));
  const criticalPlies = plies.filter(
    (p) => p.blunder || p.sacrifice || p.left_hanging || p.syzygy_drop
      || p.ply === summary.novelty_ply || p.ply === summary.geometry_4d.max_step_ply
      || (p.consensus != null && p.consensus.rank > 3),
  );
  const cons = summary.consensus_alignment;
  const consensusPlies = plies.filter((p) => p.consensus != null);

  return (
    <Stack gap={4}>
      <Panel title="Four-Plane Game Audit">
        <Stack gap={3}>
          {(summary.quality_flags.is_untimed || summary.quality_flags.is_flag_win_while_down) ? (
            <Alert>
              {summary.quality_flags.is_untimed ? 'Untimed game (no clock/speed metadata recorded). ' : ''}
              {summary.quality_flags.is_flag_win_while_down ? 'Finished by time forfeit while the losing side held a material advantage.' : ''}
            </Alert>
          ) : null}

          <div className={styles.statGrid}>
            <StatCard
              label="Verified Blunders & Sacrifices"
              value={`W ${summary.white_blunders ?? summary.white_hanging_left} (${pct(summary.white_blunder_rate ?? summary.white_hanging_rate)}) · B ${summary.black_blunders ?? summary.black_hanging_left} (${pct(summary.black_blunder_rate ?? summary.black_hanging_rate)})`}
              sub={`Raw hang W:${summary.white_hanging_left} B:${summary.black_hanging_left} · Sacs W:${summary.white_sacrifices ?? 0} B:${summary.black_sacrifices ?? 0} · Punish W:${pct(summary.white_punish_rate ?? 1)} B:${pct(summary.black_punish_rate ?? 1)}`}
            />
            <StatCard
              label="Opening, Salience & Novelty (Plane 2)"
              value={summary.novelty_ply > 0 ? `Novelty ply ${summary.novelty_ply}` : 'In corpus'}
              sub={`${summary.opening_name ? `${summary.opening_eco ?? ''} ${summary.opening_name} (${summary.opening_is_system ? 'system @ ' : ''}${summary.book_plies ?? 0}p) · ` : ''}Mean ${summary.mean_salience_bits.toFixed(2)}b (peak ${summary.peak_salience_bits.toFixed(2)}b)`}
            />
            <StatCard
              label="Substrate Consensus (Plane 4)"
              value={cons && cons.theory_plies_probed > 0
                ? `${cons.theory_plies_probed} theory plies`
                : `W+${summary.white_plies_ahead} / Eq ${summary.equal_plies} / B+${summary.black_plies_ahead}`}
              sub={cons && cons.theory_plies_probed > 0
                ? `Top-1: W ${cons.white_top1}/${cons.white_rated_moves} · B ${cons.black_top1}/${cons.black_rated_moves}${cons.line_rating != null ? ` · Line Glicko ${cons.line_rating.toFixed(0)}` : ''}`
                : `${summary.lead_changes} lead changes · ${summary.endgame_plies} EG · ${summary.syzygy_plies} Syzygy (drops W:${summary.syzygy_drops_white} B:${summary.syzygy_drops_black})`}
            />
            <StatCard
              label="4D B⁴ Trajectory (Plane 3)"
              value={`Len ${summary.geometry_4d.total_path_length_4d.toFixed(4)}`}
              sub={`EG ${summary.endgame_plies}p · Syzygy ${summary.syzygy_plies}p (drops W:${summary.syzygy_drops_white} B:${summary.syzygy_drops_black}) · max 4D jump p${summary.geometry_4d.max_step_ply}`}
            />
          </div>

          {summary.clock_stats.has_clocks ? (
            <Muted>
              Clock dynamics: White avg think {fmtDs(summary.clock_stats.white_avg_think_ds)} (sharp {fmtDs(summary.clock_stats.white_tactical_think_ds)}, min {fmtDs(summary.clock_stats.white_min_clk_ds)}, {summary.clock_stats.time_trouble_plies_white} plies &lt;30s) ·
              Black avg think {fmtDs(summary.clock_stats.black_avg_think_ds)} (sharp {fmtDs(summary.clock_stats.black_tactical_think_ds)}, min {fmtDs(summary.clock_stats.black_min_clk_ds)}, {summary.clock_stats.time_trouble_plies_black} plies &lt;30s).
            </Muted>
          ) : null}

          {plies.length > 0 ? (
            <div className={styles.timelineWrap}>
              <div className={styles.timelineHeader}>
                <strong>Multi-Plane Ply Timeline</strong>
                <Muted>
                  Click any bar to jump the board · Bars = 4D step velocity · Red dot = piece left hanging · Gold = Syzygy drop · Line = salience (bits)
                </Muted>
              </div>
              <PlyTimelineSvg
                plies={plies}
                maxStep={maxStep}
                maxBits={maxBits}
                noveltyPly={summary.novelty_ply}
                onSelectPly={onSelectPly}
              />
            </div>
          ) : null}

          {criticalPlies.length > 0 ? (
            <Stack gap={2}>
              <strong>Key Turning Points &amp; Audited Plies ({criticalPlies.length})</strong>
              <div className={styles.auditChipRow}>
                {criticalPlies.slice(0, 18).map((p) => (
                  <button
                    key={p.ply}
                    type="button"
                    className={styles.plyJumpChip}
                    onClick={() => onSelectPly?.(p.ply)}
                  >
                    <strong>{Math.ceil(p.ply / 2)}{p.white_moved ? '.' : '…'} {p.san}</strong>
                    {p.sacrifice ? <Badge>forcing sac</Badge> : null}
                    {p.blunder ? <Badge>blunder</Badge> : p.left_hanging ? <Badge>hanging</Badge> : null}
                    {p.syzygy_drop ? <Badge>Syzygy drop ({wdlLabel(p.syzygy_wdl ?? 0)})</Badge> : null}
                    {p.ply === summary.novelty_ply ? <Badge>novelty</Badge> : null}
                    {p.ply === summary.geometry_4d.max_step_ply ? <Badge>max 4D jump</Badge> : null}
                    {p.consensus && p.consensus.rank > 0 ? <Badge>#{p.consensus.rank} ({p.consensus.rating.toFixed(0)})</Badge> : null}
                  </button>
                ))}
              </div>
            </Stack>
          ) : null}

          {consensusPlies.length > 0 ? (
            <details open>
              <summary>Plane 4 · Move-by-Move Substrate Glicko-2 Consensus ({consensusPlies.length} in-theory plies)</summary>
              <Table>
                <thead>
                  <tr>
                    <Th>Ply</Th>
                    <Th>Played</Th>
                    <Th>Played Rank &amp; Glicko-2</Th>
                    <Th>Substrate #1 Move</Th>
                    <Th>Substrate #1 Rating</Th>
                  </tr>
                </thead>
                <tbody>
                  {consensusPlies.map((p) => (
                    <tr key={p.ply}>
                      <Td>
                        <button type="button" className={styles.plyJumpChip} onClick={() => onSelectPly?.(p.ply)}>
                          {Math.ceil(p.ply / 2)}{p.white_moved ? '.' : '…'} {p.san}
                        </button>
                      </Td>
                      <Td>{p.consensus!.games > 0 ? `${p.consensus!.games} games` : 'Novel / rare'}</Td>
                      <Td>
                        {p.consensus!.rank > 0
                          ? `#${p.consensus!.rank} · ${p.consensus!.rating.toFixed(0)}`
                          : 'Unattested sideline'}
                      </Td>
                      <Td><strong>{p.consensus!.best_san}</strong> ({p.consensus!.best_games} games)</Td>
                      <Td>{p.consensus!.best_rating.toFixed(0)}</Td>
                    </tr>
                  ))}
                </tbody>
              </Table>
            </details>
          ) : null}

          <details>
            <summary>Structural &amp; Tactical Craft Breakdown (White vs Black)</summary>
            <Table>
              <thead>
                <tr>
                  <Th>Structural Signal (256-bit Form Mask)</Th>
                  <Th>{summary.white ?? 'White'}</Th>
                  <Th>{summary.black ?? 'Black'}</Th>
                </tr>
              </thead>
              <tbody>
                {MOTIF_ROWS.filter((r) => summary.white_motifs[r.key] > 0 || summary.black_motifs[r.key] > 0).map((row) => (
                  <tr key={row.key}>
                    <Td>{row.label}</Td>
                    <Td>{summary.white_motifs[row.key]}</Td>
                    <Td>{summary.black_motifs[row.key]}</Td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </details>
        </Stack>
      </Panel>

      <Panel title="Plane 3 · Closest 4D B⁴ Trajectory Twins">
        <Stack gap={2}>
          <Muted>
            Pure form geometry over the 4D trajectory [c(P₀), …, c(Pₙ)] in B⁴ via <code>laplace_neighbors4d</code> &amp;{' '}
            <code>laplace_compare_curves4d</code>. Form geometry nominates structurally similar board evolutions; it never asserts semantic identity.
          </Muted>
          {twins.length === 0 ? (
            <Muted>No nearby 4D game trajectory twins found in the current substrate.</Muted>
          ) : (
            <Table>
              <thead>
                <tr>
                  <Th>Twin Game</Th>
                  <Th>Elos</Th>
                  <Th>Result</Th>
                  <Th>ECO</Th>
                  <Th>Plies</Th>
                  <Th>Fréchet 4D</Th>
                  <Th>DTW 4D</Th>
                  <Th>Hausdorff 4D</Th>
                </tr>
              </thead>
              <tbody>
                {twins.map((t) => (
                  <tr key={t.id}>
                    <Td>
                      <Link className={styles.playerLink} to={`/chess/games/${t.id}`}>
                        {t.white} vs {t.black}
                      </Link>{' '}
                      {t.titled ? <Badge>GM / Titled</Badge> : null}
                      {t.date ? <div className={styles.auditSubRow}>{t.date}</div> : null}
                    </Td>
                    <Td>{t.white_elo || '—'} / {t.black_elo || '—'}</Td>
                    <Td>{t.result}</Td>
                    <Td>{t.eco ?? '—'}</Td>
                    <Td>{t.plies ?? '—'}</Td>
                    <Td>{t.frechet_4d.toFixed(5)}</Td>
                    <Td>{t.dtw_4d != null ? t.dtw_4d.toFixed(5) : '—'}</Td>
                    <Td>{t.hausdorff_4d != null ? t.hausdorff_4d.toFixed(5) : '—'}</Td>
                  </tr>
                ))}
              </tbody>
            </Table>
          )}
        </Stack>
      </Panel>

      {cross_corpus.length > 0 ? (
        <Panel title="Plane 4 · Cross-Corpus Witnessed Testimony">
          <Stack gap={2}>
            <Muted>
              Exact attested definitions and opening names from non-chess &amp; reference witnesses sharing the same BLAKE3
              handles as the motifs and ECO code observed in this game.
            </Muted>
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
                {cross_corpus.map((b, idx) => (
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
          </Stack>
        </Panel>
      ) : null}

      {summary.white && summary.black ? (
        <Muted>
          Compare player career audits:{' '}
          <Link className={styles.playerLink} to={playerPath(summary.white)}>{summary.white}</Link> ·{' '}
          <Link className={styles.playerLink} to={playerPath(summary.black)}>{summary.black}</Link>
        </Muted>
      ) : null}
    </Stack>
  );
}

function PlyTimelineSvg({
  plies,
  maxStep,
  maxBits,
  noveltyPly,
  onSelectPly,
}: {
  plies: ChessAuditPly[];
  maxStep: number;
  maxBits: number;
  noveltyPly: number;
  onSelectPly?: (ply: number) => void;
}) {
  const width = 760;
  const height = 132;
  const padX = 12;
  const padY = 14;
  const innerW = width - padX * 2;
  const innerH = height - padY * 2;
  const barW = Math.max(2, innerW / Math.max(1, plies.length));

  const salPoints = plies.map((p, i) => {
    const x = padX + i * barW + barW / 2;
    const y = padY + innerH - (p.salience_bits / maxBits) * (innerH * 0.85);
    return `${x.toFixed(1)},${y.toFixed(1)}`;
  }).join(' ');

  return (
    <svg className={styles.timelineSvg} viewBox={`0 0 ${width} ${height}`} role="img" aria-label="Multi-plane ply timeline">
      <line x1={padX} y1={padY + innerH / 2} x2={width - padX} y2={padY + innerH / 2} stroke="currentColor" strokeOpacity="0.18" strokeDasharray="3 3" />
      {plies.map((p, i) => {
        const x = padX + i * barW;
        const h = Math.max(3, (p.step_4d / maxStep) * (innerH * 0.45));
        const midY = padY + innerH / 2;
        const y = p.material >= 0 ? midY - h : midY;
        const fill = p.material > 0 ? 'var(--color-accent)' : p.material < 0 ? 'var(--color-danger, #c94a4a)' : 'var(--color-text-muted)';
        return (
          <g
            key={p.ply}
            className={styles.timelineBar}
            onClick={() => onSelectPly?.(p.ply)}
          >
            <title>
              {`Ply ${p.ply}: ${p.san} · ${p.phase} · ${p.salience_bits.toFixed(1)} bits · 4D step ${p.step_4d.toFixed(4)}${p.left_hanging ? ' · LEFT HANGING' : ''}${p.syzygy_wdl != null ? ` · Syzygy ${wdlLabel(p.syzygy_wdl)}` : ''}`}
            </title>
            <rect x={x} y={y} width={Math.max(1.5, barW - 1)} height={h} fill={fill} fillOpacity={p.syzygy_wdl != null ? 0.9 : 0.55} />
            {p.ply === noveltyPly ? (
              <line x1={x + barW / 2} y1={padY} x2={x + barW / 2} y2={height - padY} stroke="var(--color-gold, #d4a72c)" strokeWidth="1.5" />
            ) : null}
            {p.left_hanging ? (
              <circle cx={x + barW / 2} cy={p.white_moved ? padY + 6 : height - padY - 6} r="3.5" fill="var(--color-danger, #d9383a)" />
            ) : null}
            {p.syzygy_drop ? (
              <circle cx={x + barW / 2} cy={midY} r="4" fill="var(--color-gold, #d4a72c)" />
            ) : null}
          </g>
        );
      })}
      <polyline points={salPoints} fill="none" stroke="var(--color-accent)" strokeWidth="1.5" strokeOpacity="0.85" />
    </svg>
  );
}
