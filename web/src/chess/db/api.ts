import { apiGet, apiPost, type ApiOptions } from '../../api/client';
import type {
  ChessFideLinkReceipt,
  ChessGameAuditResponse,
  ChessGameResponse,
  ChessGamesResponse,
  ChessPlayerAuditResponse,
  ChessPlayerResponse,
  ChessPlayersResponse,
  ChessTag,
  FideSearchResponse,
} from './types';

/** The witness whose games are the ones Laplace itself played. */
export const LAPLACE_WITNESS = 'Laplace';

/** The page of one player, addressed by the name as written. */
export const playerPath = (name: string) => `/chess/players/${encodeURIComponent(name)}`;

/** Recorded players (all when search is empty, or matching a name / word), most games first. */
export function chessPlayers(
  params: { search?: string; limit?: number; offset?: number } = {},
  opts: ApiOptions = {},
) {
  const q = new URLSearchParams();
  if (params.search) q.set('search', params.search);
  if (params.limit != null) q.set('limit', String(params.limit));
  if (params.offset != null) q.set('offset', String(params.offset));
  return apiGet<ChessPlayersResponse>(`/chess/db/players?${q}`, opts);
}

/** One player's record, source ratings, opponents and a page of games, newest first. */
export function chessPlayer(
  name: string,
  params: { limit?: number; offset?: number; opponents?: number } = {},
  opts: ApiOptions = {},
) {
  const q = new URLSearchParams({ name });
  if (params.limit != null) q.set('limit', String(params.limit));
  if (params.offset != null) q.set('offset', String(params.offset));
  if (params.opponents != null) q.set('opponents', String(params.opponents));
  return apiGet<ChessPlayerResponse>(`/chess/db/player?${q}`, opts);
}

/** The games Laplace itself played, newest first. */
export function chessLaplaceGames(
  params: { limit?: number; offset?: number } = {},
  opts: ApiOptions = {},
) {
  const q = new URLSearchParams({ witness: LAPLACE_WITNESS });
  q.set('limit', String(params.limit ?? 200));
  q.set('offset', String(params.offset ?? 0));
  return apiGet<ChessGamesResponse>(`/chess/db/games?${q}`, opts);
}

/** One game: its tags and its replayed plies. */
export async function chessGame(id: string, opts: ApiOptions = {}) {
  const game=await apiGet<ChessGameResponse>(`/chess/db/game?id=${encodeURIComponent(id)}`, opts);
  if(game.id?.toLowerCase()!==id.toLowerCase()) throw new Error('Game identity does not match the selected record.');
  return game;
}

/** Admin-only: persist and witness a curated FIDE-to-provider player link. */
export function linkChessPlayerFide(
  payload: { fide_id: string; provider: 'chesscom' | 'lichess' | 'fide'; username: string },
  opts: ApiOptions = {},
) {
  return apiPost<ChessFideLinkReceipt>('/v1/admin/chess/fide-link', payload, opts);
}

/** Multi-plane audit of one recorded game (Planes 1-4: masks, salience, 4D GM twins, Syzygy, cross-corpus). */
export function chessGameAudit(id: string, opts: ApiOptions = {}) {
  return apiGet<ChessGameAuditResponse>(`/chess/db/game/audit?id=${encodeURIComponent(id)}`, opts);
}

/** Multi-plane career Pareto & signature-game audit for one player. */
export function chessPlayerAudit(name: string, limit = 25, opts: ApiOptions = {}) {
  const q = new URLSearchParams({ name, limit: String(limit) });
  return apiGet<ChessPlayerAuditResponse>(`/chess/db/player/audit?${q}`, opts);
}

/** Official FIDE player search enriched with verified Chess.com & Lichess crosswalk handles. */
export function searchFidePlayers(query: string, limit = 15, opts: ApiOptions = {}) {
  const q = new URLSearchParams({ q: query, limit: String(limit) });
  return apiGet<FideSearchResponse>(`/chess/db/fide/search?${q}`, opts);
}

/** The value of one PGN tag, or null when the source did not write it. */
export function tagValue(tags: ChessTag[], name: string): string | null {
  return tags.find((tag) => tag.name === name)?.value ?? null;
}

/** A PGN clock reading ("H:MM:SS(.f)" or "M:SS") in seconds; null when it is not one. */
export function clockSeconds(clock: string | null | undefined): number | null {
  if (!clock) return null;
  const parts = clock.trim().split(':');
  if (parts.length < 2 || parts.length > 3 || parts.some((part) => !/^\d+(\.\d+)?$/.test(part))) return null;
  return parts.reduce((total, part) => total * 60 + Number(part), 0);
}
