/** Parameter field definitions and defaults for each Chess Lab job kind. */
import type { LabExperiment } from './experiments';
import type { LabJobSpec } from './sse';

export type FieldDef =
  | { key: string; label: string; type: 'number'; min: number; max?: number; step?: number; unit?: string; help?: string; placeholder?: string }
  | { key: string; label: string; type: 'text' | 'password'; help?: string; placeholder?: string }
  | { key: string; label: string; type: 'select'; options: string[]; help?: string; optionLabels?: Record<string, string> }
  | { key: string; label: string; type: 'bool'; help?: string };

export const JOB_FIELDS: Record<string, FieldDef[]> = {
  'substrate-test': [
    {
      key: 'mode',
      label: 'Decision mode',
      type: 'select',
      options: ['transition', 'off'],
      optionLabels: {
        transition: 'Laplace — substrate forward pass',
        off: 'Off — sanity (pure vs pure)',
      },
      help: 'Laplace fuses position, move-physicality, and child-structure evidence; Off runs the conventional control.',
    },
    { key: 'games', label: 'Games', type: 'number', min: 1, help: 'More games = tighter Elo estimate. No upper limit.', placeholder: '100' },
    { key: 'depth', label: 'Control depth', type: 'number', min: 1, max: 12, help: 'Depth of the conventional control. Laplace independently fuses transition, move-physicality, and child-structure evidence.' },
    { key: 'maxPlies', label: 'Max plies', type: 'number', min: 10, max: 400, help: 'Declare a draw if the game exceeds this length.' },
    { key: 'concurrency', label: 'Parallel games', type: 'number', min: 0, help: '0 = use all performance CPU cores.', placeholder: '0' },
    { key: 'openings', label: 'Opening book', type: 'bool', help: 'Seed from ingested ECO positions instead of random starts.' },
  ],
  ladder: [
    { key: 'games', label: 'Games per term', type: 'number', min: 1, help: 'Each of 6 eval terms runs this many games. Total = ×6.', placeholder: '100' },
    { key: 'depth', label: 'Search depth', type: 'number', min: 1, max: 12 },
    { key: 'maxPlies', label: 'Max plies', type: 'number', min: 10, max: 400, help: 'Draw adjudication cutoff.' },
    { key: 'concurrency', label: 'Core budget', type: 'number', min: 0, help: 'Shared across all 6 terms in parallel. 0 = all performance cores.', placeholder: '0' },
  ],
  tactics: [
    { key: 'depth', label: 'Search depth', type: 'number', min: 1, max: 16, help: 'Depth for each mate puzzle.' },
  ],
  review: [
    { key: 'path', label: 'PGN path (server)', type: 'text', help: 'Absolute path on the API host.', placeholder: 'D:\\Data\\…\\games.pgn' },
    { key: 'depth', label: 'Analysis depth', type: 'number', min: 1, max: 12 },
    { key: 'maxGames', label: 'Max games', type: 'number', min: 1, max: 100 },
  ],
  'player-games-fetch': [
    { key: 'user', label: 'Username', type: 'text', placeholder: 'DrNykterstein' },
    { key: 'site', label: 'Source', type: 'select', options: ['chesscom', 'lichess'], optionLabels: { chesscom: 'Chess.com', lichess: 'Lichess' } },
    { key: 'fideId', label: 'FIDE ID (optional)', type: 'text', help: 'Leave empty for games only. Supplying an ID when writing will create or update a curated identity link.', placeholder: '1503014' },
    { key: 'all', label: 'Ingest all games', type: 'bool', help: 'Omit the provider cap and stream the complete available archive.' },
    { key: 'max', label: 'Game limit', type: 'number', min: 1, help: 'Used only when “Ingest all games” is off.', placeholder: '1000' },
    { key: 'ingest', label: 'Write to Laplace', type: 'bool', help: 'Admin curated corpus operation (ingestion.manage): witness downloaded games at StructuredCorpus and optional FIDE links at AcademicCurated.' },
  ],
  'player-profile': [
    { key: 'user', label: 'Username', type: 'text', placeholder: 'MagnusCarlsen' },
    { key: 'site', label: 'Source', type: 'select', options: ['chesscom', 'lichess'], optionLabels: { chesscom: 'Chess.com', lichess: 'Lichess' } },
    { key: 'fideId', label: 'FIDE ID', type: 'text', help: 'Required to associate identities. For profile inspection, leave blank to check existing links.', placeholder: '1503014' },
    { key: 'ingest', label: 'Associate player identities', type: 'bool', help: 'Admin curated corpus operation (ingestion.manage): persist and witness the (FIDE ID, provider, username) link at AcademicCurated when a FIDE ID is provided.' },
  ],
  'fide-search': [
    { key: 'query', label: 'Player name', type: 'text', help: 'Search the official FIDE ratings database by real name.', placeholder: 'Carlsen, Magnus' },
    { key: 'limit', label: 'Candidate limit', type: 'number', min: 1 },
  ],
  'fide-profile': [
    { key: 'fideId', label: 'FIDE ID', type: 'text', help: 'Official FIDE ID to look up and ingest via its linked Chess.com / Lichess account.', placeholder: '1503014' },
    { key: 'site', label: 'Preferred site', type: 'select', options: ['auto', 'chesscom', 'lichess'], optionLabels: { auto: 'Auto (Chess.com, else Lichess)', chesscom: 'Chess.com', lichess: 'Lichess' } },
    { key: 'all', label: 'Ingest full archive', type: 'bool', help: 'Omit game limit and ingest every available game.' },
    { key: 'max', label: 'Game limit', type: 'number', min: 1, help: 'Used when full archive is off.', placeholder: '500' },
    { key: 'ingest', label: 'Acquire & witness games', type: 'bool', help: 'Import games using the existing link. Leave off to inspect the profile only.' },
  ],
  'fide-roster': [
    {
      key: 'cohort', label: 'Official ranking', type: 'select',
      options: ['open', 'women', 'juniors', 'girls', 'men_rapid', 'women_rapid', 'juniors_rapid', 'girls_rapid', 'men_blitz', 'women_blitz', 'juniors_blitz', 'girls_blitz'],
      optionLabels: {
        open: 'Standard open', women: 'Standard women', juniors: 'Standard juniors', girls: 'Standard girls',
        men_rapid: 'Rapid open', women_rapid: 'Rapid women', juniors_rapid: 'Rapid juniors', girls_rapid: 'Rapid girls',
        men_blitz: 'Blitz open', women_blitz: 'Blitz women', juniors_blitz: 'Blitz juniors', girls_blitz: 'Blitz girls',
      },
    },
    { key: 'population', label: 'Player selection', type: 'select', options: ['ranked','linked','all-linked'],
      optionLabels: {ranked:'Top ranked',linked:'Top with eligible accounts','all-linked':'All with eligible accounts'},
      help: 'Uses the active official ranking above. Top ranked keeps players even if no account is available.' },
    { key: 'limit', label: 'Top players', type: 'number', min: 1 },
    { key: 'site', label: 'Preferred site', type: 'select', options: ['auto', 'chesscom', 'lichess'], optionLabels: { auto: 'Auto (Chess.com, else Lichess)', chesscom: 'Chess.com', lichess: 'Lichess' } },
    { key: 'everyAccount', label: 'Every eligible account', type: 'bool',
      help: 'Off uses one preferred account per player. On includes all non-conflicting handles for the chosen site, or both sites with Auto.' },
    { key: 'all', label: 'Full archive per account', type: 'bool', help: 'Acquire every available game for each selected account.' },
    { key: 'maxPerPlayer', label: 'Games per player', type: 'number', min: 1, help: 'Oldest first. Applied to each selected account.', placeholder: '200' },
    { key: 'ingest', label: 'Seed linked players now', type: 'bool', help: 'Off previews the selected accounts. On writes games across the full selection, including rows outside the current page.' },
  ],
};

export const FALLBACK_JOBS: LabJobSpec[] = [{ kind: 'substrate-test', label: 'Substrate test', default: { games: '20', depth: '4', mode: 'transition' } }];

function fieldDefault(f: FieldDef): string {
  if (f.type === 'bool') return 'false';
  if (f.type === 'select') return f.options[0];
  return f.type === 'number' ? String(f.min) : '';
}

export function paramsFor(kind: string, spec: LabJobSpec | undefined): Record<string, string> {
  const out: Record<string, string> = {};
  for (const f of JOB_FIELDS[kind] ?? []) out[f.key] = spec?.default?.[f.key] ?? fieldDefault(f);
  return out;
}

export function requiresFor(exp: LabExperiment | undefined): string[] {
  return exp?.requires ?? [];
}
