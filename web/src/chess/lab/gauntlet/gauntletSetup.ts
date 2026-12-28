/** Gauntlet match setup types, defaults and required-binary table. */

export const ENGINES: { key: string; label: string; fix: string }[] = [
  { key: 'stockfish', label: 'Stockfish', fix: 'LAPLACE_STOCKFISH' },
  { key: 'laplaceUci', label: 'laplace-uci', fix: 'ships beside the API host — publish it' },
];

export interface Preview {
  fileName: string;
  arguments: string[];
  commandLine: string;
  workingDirectory: string;
  games: number;
  ready: boolean;
  missing: { name: string; hint: string; looked: string | null; source: string }[];
}

export function matchProblem(setup: Setup) {
  const whole = (value: string, min: number, max = 2147483647) =>
    /^\d+$/.test(value) && Number(value) >= min && Number(value) <= max;
  if (setup.clock === 'depth' && !whole(setup.depth, 1, 20)) return 'Enter a search depth from 1 to 20.';
  if (setup.clock === 'seconds' && !(Number(setup.st) >= 0.1 && Number(setup.st) <= 10))
    return 'Enter seconds per move from 0.1 to 10.';
  if (!whole(setup.rounds, 2)) return 'Enter a whole number of games, at least 2.';
  if (!whole(setup.concurrency, 1)) return 'Games in flight must be a positive whole number.';
  if (setup.limitStrength && !whole(setup.elo, 100)) return 'Enter a whole Elo cap of at least 100.';
  for (const [label, value] of [
    ['Stockfish threads', setup.stockfishThreads],
    ['Stockfish hash', setup.stockfishHashMb],
  ]) {
    if (value.trim() && !whole(value, 1)) return `${label} must be a positive whole number, or blank to use the engine default.`;
  }
  return null;
}

/** Keep the command preview and the actual start request on identical parameters. */
export function matchOptions(setup: Setup): Record<string, string> {
  return {
    laplaceProfile: setup.laplaceProfile,
    stockfishProfile: setup.stockfishProfile,
    conductor: setup.conductor,
    ...(setup.variant !== 'standard' ? { variant: setup.variant } : {}),
    rounds: setup.rounds,
    depth: setup.clock === 'depth' ? setup.depth : '0',
    st: setup.clock === 'seconds' ? setup.st : '0',
    elo: setup.elo,
    limitStrength: String(setup.limitStrength),
    concurrency: setup.concurrency,
    stockfishThreads: setup.stockfishThreads,
    stockfishHashMb: setup.stockfishHashMb,
    stockfishNumaPolicy: setup.stockfishNumaPolicy,
    stockfishSyzygyPath: setup.stockfishSyzygyPath,
  };
}

export type ChessVariant = 'standard' | 'chess960';

export interface Setup {
  laplaceProfile: string;
  stockfishProfile: string;
  conductor: 'fastchess' | 'cutechess';
  variant: ChessVariant;
  clock: 'seconds' | 'depth';
  st: string;
  depth: string;
  rounds: string;
  elo: string;
  limitStrength: boolean;
  concurrency: string;
  stockfishThreads: string;
  stockfishHashMb: string;
  stockfishNumaPolicy: string;
  stockfishSyzygyPath: string;
  ingest: boolean;
}

export const DEFAULT_SETUP: Setup = {
  laplaceProfile: '',
  stockfishProfile: '',
  conductor: 'fastchess',
  variant: 'standard',
  clock: 'seconds',
  st: '1',
  depth: '8',
  rounds: '10',
  elo: '2000',
  limitStrength: true,
  concurrency: '1',
  stockfishThreads: '',
  stockfishHashMb: '',
  stockfishNumaPolicy: '',
  stockfishSyzygyPath: '',
  ingest: true,
};

export interface GameRow {
  index: number;
  white: string;
  black: string;
  result: string;
}

export const RUNNING = new Set(['Running', 'Pending']);
