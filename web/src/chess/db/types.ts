/**
 * Chess reads served by the modular host under /modular/api/chess. A player is a name
 * exactly as a PGN White/Black tag writes it; a game is its record's 32-hex id.
 */

/**
 * A record over recorded games. `unscored` is games whose source never asserted
 * a result: abstentions, reported rather than folded into the score. `score` is
 * the chess convention (wins + draws/2) over the games that were scored.
 */
export interface ChessRecord {
  games: number;
  wins: number;
  draws: number;
  losses: number;
  unscored: number;
  score: number | null;
}

/** Official FIDE profile linked to a recorded chess player. */
export interface ChessFideProfile {
  id: string;
  name: string | null;
  title: string | null;
  federation: string | null;
  sex: string | null;
  flag: string | null;
  birth_year: number | null;
  standard: number | null;
  rapid: number | null;
  blitz: number | null;
}

/** Another linked handle/alias for the same FIDE player identity. */
export interface ChessPlayerAlias {
  name: string;
  kind: 'fide' | 'chesscom' | 'lichess';
  games: number;
}

/** Admin receipt returned by POST /v1/admin/chess/fide-link. */
export interface ChessFideLinkReceipt {
  ok: boolean;
  fide_id: string;
  provider: 'chesscom' | 'lichess' | 'fide';
  username: string;
  path: string;
  witness: string;
  trust_class: string;
}

/** One name of the player search. `games_complete: false` means the count hit a cap. */
export interface ChessPlayerRow {
  name: string;
  games: number;
  games_complete: boolean;
  fide_id?: string | null;
  title?: string | null;
}

export type ChessPlayerSummary = ChessPlayerRow;

export interface ChessPlayersResponse {
  search: string;
  offset: number;
  total: number;
  players: ChessPlayerRow[];
}

/** A source Elo tag (WhiteElo/BlackElo) the player carried, and the games that carried it. */
export interface ChessRatingRow {
  rating: number;
  games: number;
}

/** A head-to-head line. Wins and losses are the page's player's. */
export interface ChessOpponentRow extends ChessRecord {
  name: string;
}

/** A game as a list row. `date` is "YYYY.MM.DD" as the source wrote it. */
export interface ChessGameRow {
  id: string;
  line: string | null;
  white: string | null;
  black: string | null;
  result: string | null;
  date: string | null;
  event: string | null;
  eco: string | null;
  /** The game's movetext, which the opening read takes; null when the game carries none. */
  movetext: string | null;
}

/** A game row of the player read. `outcome` is the page's player's: 2 win, 1 draw, 0 loss, null unscored. */
export interface ChessPlayerGameRow extends ChessGameRow {
  as_white: boolean;
  both_sides?: boolean;
  opponent: string | null;
  outcome: number | null;
}

export interface ChessPlayerResponse {
  name: string;
  fide?: ChessFideProfile | null;
  aliases?: ChessPlayerAlias[];
  overall: ChessRecord;
  as_white: ChessRecord;
  as_black: ChessRecord;
  peak_rating: number | null;
  ratings: ChessRatingRow[];
  opponents_total: number;
  opponents: ChessOpponentRow[];
  /** All the player's games; `games` is one page of them, newest first. */
  total: number;
  offset: number;
  games: ChessPlayerGameRow[];
}

/** The games one witness recorded, newest first. */
export interface ChessGamesResponse {
  witness: string;
  total: number;
  offset: number;
  games: ChessGameRow[];
}

/** One PGN tag as written. */
export interface ChessTag {
  name: string;
  value: string | null;
}

/**
 * One ply of a replayed game. `position` is the id of the board after the move, shared
 * with every other game that reached the same board. `clock` is the mover's remaining
 * clock exactly as the PGN comment wrote it.
 */
export interface ChessPlyRow {
  ply: number;
  san: string;
  uci: string;
  fen: string;
  white_moved: boolean;
  position: string;
  clock: string | null;
}

/** One game: its tags in the source's order and its replayed plies. */
export interface ChessGameResponse extends ChessGameRow {
  tags: ChessTag[];
  start_fen: string | null;
  /** False when the game did not replay; plies may then be partial or empty. */
  complete: boolean;
  plies: ChessPlyRow[];
}

export interface ChessSideMotifs {
  forks: number;
  pins: number;
  skewers: number;
  discovered_attacks: number;
  checks: number;
  king_ring_attacks: number;
  back_rank_threats: number;
  passed_pawn_plies: number;
  promo_threats: number;
  open_file_rook_plies: number;
  seventh_rank_rook_plies: number;
  bishop_pair_plies: number;
  connected_rooks_plies: number;
  king_exposed_plies: number;
}

export interface ChessTwinGame {
  plane?: number;
  id: string;
  line?: string;
  white: string;
  black: string;
  white_elo: number;
  black_elo: number;
  result: string;
  date?: string | null;
  eco?: string | null;
  plies?: number;
  titled: boolean;
  geodesic_4d?: number;
  frechet_4d: number;
  dtw_4d?: number | null;
  hausdorff_4d?: number | null;
}

export interface ChessCrossCorpusBridge {
  plane: number;
  term: string;
  relation: string;
  witness: string;
  text: string;
  claim_id: string;
  rating: number | null;
}

export interface ChessPhaseStats {
  moves: number;
  hanging: number;
  blunders: number;
  sacrifices: number;
  hanging_rate: number;
  blunder_rate: number;
  craft_density: number;
}

export interface ChessPlyConsensus {
  rank: number;
  games: number;
  rating: number;
  best_san: string;
  best_games: number;
  best_rating: number;
}

export interface ChessAuditPly {
  ply: number;
  san: string;
  white_moved: boolean;
  phase: string;
  material: number;
  left_hanging: boolean;
  blunder?: boolean;
  sacrifice?: boolean;
  punished?: boolean;
  df: number;
  salience_bits: number;
  radius_4d: number;
  step_4d: number;
  clock_ds: number;
  think_ds: number;
  syzygy_wdl: number | null;
  syzygy_dtz: number | null;
  syzygy_drop: boolean;
  consensus?: ChessPlyConsensus | null;
  motifs: string[];
}

export interface ChessGameAuditResponse {
  id: string;
  line: string | null;
  summary: {
    result: string | null;
    white: string | null;
    black: string | null;
    white_elo: number | null;
    black_elo: number | null;
    date: string | null;
    event: string | null;
    eco: string | null;
    opening_name?: string | null;
    opening_eco?: string | null;
    opening_is_system?: boolean;
    book_plies?: number;
    time_control: string | null;
    termination: string | null;
    speed: string | null;
    plies: number;
    white_moves: number;
    black_moves: number;
    white_hanging_left: number;
    black_hanging_left: number;
    white_hanging_rate: number;
    black_hanging_rate: number;
    white_blunders?: number;
    black_blunders?: number;
    white_blunder_rate?: number;
    black_blunder_rate?: number;
    white_sacrifices?: number;
    black_sacrifices?: number;
    white_punish_rate?: number;
    black_punish_rate?: number;
    white_plies_ahead: number;
    black_plies_ahead: number;
    equal_plies: number;
    lead_changes: number;
    comeback_plies: number;
    tactical_plies: number;
    endgame_plies: number;
    syzygy_plies: number;
    syzygy_drops_white: number;
    syzygy_drops_black: number;
    novelty_ply: number;
    mean_salience_bits: number;
    peak_salience_bits: number;
    white_motifs: ChessSideMotifs;
    black_motifs: ChessSideMotifs;
    phase_discipline?: {
      white: { opening: ChessPhaseStats; middlegame: ChessPhaseStats; endgame: ChessPhaseStats };
      black: { opening: ChessPhaseStats; middlegame: ChessPhaseStats; endgame: ChessPhaseStats };
    };
    consensus_alignment?: {
      plane: number;
      theory_plies_probed: number;
      white_top1: number;
      white_top3: number;
      white_rated_moves: number;
      white_avg_rating: number;
      black_top1: number;
      black_top3: number;
      black_rated_moves: number;
      black_avg_rating: number;
      line_rating: number | null;
      line_matches: number;
    };
    clock_stats: {
      has_clocks: boolean;
      white_avg_think_ds: number;
      black_avg_think_ds: number;
      white_tactical_think_ds: number;
      black_tactical_think_ds: number;
      white_min_clk_ds: number;
      black_min_clk_ds: number;
      time_trouble_plies_white: number;
      time_trouble_plies_black: number;
    };
    geometry_4d: {
      plane: number;
      mean_radius: number;
      min_radius: number;
      max_step_4d: number;
      max_step_ply: number;
      total_path_length_4d: number;
    };
    quality_flags: {
      is_untimed: boolean;
      is_short: boolean;
      is_flag_win_while_down: boolean;
      board_checkmate: boolean;
      board_stalemate: boolean;
      titled_game: boolean;
    };
  };
  plies: ChessAuditPly[];
  twins: ChessTwinGame[];
  cross_corpus: ChessCrossCorpusBridge[];
}

export interface ChessAuditedGameRow {
  id: string;
  line: string;
  lens?: string;
  reason?: string;
  white: string;
  black: string;
  opponent: string;
  result: string;
  date: string | null;
  event: string | null;
  eco: string | null;
  opening_name?: string | null;
  opening_is_system?: boolean;
  book_plies?: number;
  termination: string | null;
  speed: string | null;
  as_white: boolean;
  outcome: number;
  self_elo: number;
  opp_elo: number;
  plies: number;
  has_clocks: boolean;
  is_untimed: boolean;
  is_flag_while_down: boolean;
  pareto: boolean;
  self_hanging_left: number;
  self_hanging_rate: number;
  self_blunders?: number;
  self_blunder_rate?: number;
  self_sacrifices?: number;
  opp_hanging_left: number;
  opp_hanging_rate: number;
  punish_rate?: number;
  craft_count: number;
  craft_density: number;
  plies_down_material: number;
  plies_ahead_material: number;
  lead_changes: number;
  wire_to_wire: boolean;
  endgame_plies: number;
  syzygy_plies: number;
  tactical_plies: number;
  dist_from_centroid_4d?: number;
  novelty_ply: number | null;
  mean_salience_bits: number | null;
  peak_salience_bits: number | null;
  gm_twin: ChessTwinGame | null;
}

export interface ChessRepertoireRow {
  eco: string | null;
  name: string;
  as_white: boolean;
  is_system?: boolean;
  games: number;
  wins: number;
  draws: number;
  losses: number;
  score: number;
  avg_opp_elo: number;
  avg_hang_rate: number;
  avg_blunder_rate: number;
  avg_book_plies: number;
  best_game: { id: string; opponent: string; opp_elo: number } | null;
}

export interface ChessCareerStyleTwin {
  id: string;
  white: string;
  black: string;
  white_elo: number;
  black_elo: number;
  result: string;
  eco: string | null;
  plies: number;
  titled: boolean;
  geodesic_4d: number;
}

export interface ChessPlayerAuditResponse {
  name: string;
  coverage?: {
    recorded: number;
    invalid_ids: number;
    missing_paths: number;
    missing_path_games: { id: string; line: string }[];
    twin_probes: number;
    evaluated: number;
    evaluated_wins: number;
    short_wins: number;
    unscored: number;
    incomplete_masks: number;
    rate_games: number;
    eligible: number;
    frontier: number;
    output_limit: number;
    shortlisted: number;
    repertoire_rows: number;
  };
  fide?: ChessFideProfile | null;
  aliases?: ChessPlayerAlias[];
  corpus_profile: {
    total_games: number;
    wins: number;
    losses: number;
    draws: number;
    competitive_wins: number;
    used_timed_filter: boolean;
    untimed_wins: number;
    flag_while_down_wins: number;
    checkmate_wins: number;
    comeback_wins: number;
    wire_to_wire_wins: number;
    syzygy_games: number;
    verified_sacrifices?: number;
    career_punish_rate?: number;
    avg_plies: number;
    avg_self_hanging_rate: number;
    avg_self_blunder_rate?: number;
    avg_opp_hanging_rate: number;
    phase_discipline?: {
      opening: ChessPhaseStats;
      middlegame: ChessPhaseStats;
      endgame: ChessPhaseStats;
    };
    style_4d?: {
      plane: number;
      win_loss_separation: number;
      dispersion: number;
      games_mapped: number;
    };
    motifs: ChessSideMotifs;
    terminations: Record<string, number>;
    speeds: Record<string, number>;
  };
  career_style_twins?: ChessCareerStyleTwin[];
  repertoire?: ChessRepertoireRow[];
  notable_caveats: ChessAuditedGameRow[];
  signature_games: ChessAuditedGameRow[];
  pareto_frontier: ChessAuditedGameRow[];
  candidates: ChessAuditedGameRow[];
  cross_corpus?: ChessCrossCorpusBridge[];
}

export interface FideSearchCandidate {
  fide_id: string;
  name: string;
  title: string | null;
  federation: string | null;
  standard: number | null;
  rapid: number | null;
  blitz: number | null;
  birth_year: number | null;
  chesscom: string | null;
  lichess: string | null;
}

export interface FideSearchResponse {
  query: string;
  items: FideSearchCandidate[];
}
