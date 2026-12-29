import { apiGet, apiPost } from '../../api/client';

/**
 * The modular substrate's opening reads. An opening is a recorded line [P0, M0, P1, …]
 * sharing its positions with every game that reaches them; its name and ECO code are
 * claims attested on that line. The UI sends a FEN or movetext and renders what comes
 * back: position ids come from the Engine and are never computed here.
 */
export interface OpeningLine {
  line: string | null;
  name: string | null;
  eco: string | null;
  plies: number | null;
  /** True when matched by a partial-board opening system (e.g. The Cow, Hippopotamus, Hedgehog). */
  system?: boolean;
  standing?: { rating: number; deviation: number } | null;
}

/** GET /modular/api/chess/position: openings ordered by plies ascending, the most specific last. */
export interface PositionOpeningsResponse {
  position: string;
  openings: OpeningLine[];
  /** Played game lines containing this position. */
  games: number;
  /** Opening-book lines containing this position. */
  book_lines?: number;
}

export interface GameOpeningsPly {
  ply: number;
  position: string;
  openings: OpeningLine[];
}

/** POST /modular/api/chess/game-openings: one read per game, every ply's position at once. */
export interface GameOpeningsResponse {
  line: string;
  plies: GameOpeningsPly[];
  deepest: OpeningLine | null;
  /** The first ply whose position no named opening contains; null when the game never leaves book. */
  out_of_book_at: number | null;
}

export const positionOpenings = (fen: string, signal?: AbortSignal) =>
  apiGet<PositionOpeningsResponse>(`/chess/db/position?fen=${encodeURIComponent(fen)}`, { signal });

export const gameOpenings = (pgn: string, signal?: AbortSignal) =>
  apiPost<GameOpeningsResponse>('/chess/db/game-openings', { pgn }, { signal });

export const gameOpeningsByLine = (line: string, signal?: AbortSignal) =>
  apiPost<GameOpeningsResponse>('/chess/db/game-openings', { line }, { signal });

/** The most specific opening: the longest line that still contains the position. */
export const mostSpecific = (openings: OpeningLine[]) => openings.at(-1) ?? null;

/** One batched read for a page of games (at most 512): an array aligned with pgns/lines, each
 * { deepest } (null for a game with an illegal move or no named position). */
export interface GameDeepestOpening { deepest: OpeningLine | null }
export const gameOpeningsBatch = (pgns: string[], signal?: AbortSignal) =>
  apiPost<GameDeepestOpening[]>('/chess/db/game-openings', { pgns }, { signal });

export const gameOpeningsBatchByLines = (lines: string[], signal?: AbortSignal) =>
  apiPost<GameDeepestOpening[]>('/chess/db/game-openings', { lines }, { signal });

/** Syzygy win/draw/loss as the endpoint names it (win, draw, loss, and the 50-move-rule cases). */
export type Wdl = string;

/**
 * GET /chess/db/tablebase: Syzygy verdicts recorded as claims on the same position
 * ids. `wdl`/`dtz` are from the side to move's view (and for each move, the mover's
 * result after playing it), best move first. Positions without a recorded table give null verdicts.
 */
export interface TablebaseResponse {
  position: string;
  wdl: Wdl | null;
  dtz: number | null;
  moves: { san: string; position: string; wdl: Wdl | null; dtz: number | null }[];
}

export const positionTablebase = (fen: string, signal?: AbortSignal) =>
  apiGet<TablebaseResponse>(`/chess/db/tablebase?fen=${encodeURIComponent(fen)}`, { signal });

/** Syzygy tables cover at most five pieces here; more is never asked. */
export const TABLEBASE_PIECES = 5;
export const pieceCount = (fen: string) => (fen.split(' ')[0].match(/[prnbqkPRNBQK]/g) ?? []).length;
