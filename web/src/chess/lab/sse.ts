import { apiFetch } from '../../api/client';

export interface LinkedAccount { site: 'lichess' | 'chesscom'; user: string; conflict?: boolean }

export interface LabEvent {
  at?: string;
  // log
  level?: string;
  message?: string;
  // progress
  done?: number;
  total?: number;
  label?: string;
  // metric
  name?: string;
  value?: number;
  unit?: string;
  // table
  title?: string;
  columns?: string[];
  rows?: string[][];
  action?: { label: string; kind: string; configKey: string; valueColumn: number;
    accounts?: Record<string, LinkedAccount[]>; preferredSite?: string; gamesPerPlayer?: number | null };
  // per-game
  index?: number;
  white?: string;
  black?: string;
  result?: string;
  pgnPath?: string;
  // board (one ply of a live game — presence of `fen` marks it)
  game?: number;
  ply?: number;
  uci?: string;
  fen?: string;
  // done
  finalState?: string;
}

export interface LabJob {
  id: string;
  kind: string;
  state: string;
  config?: Record<string, string>;
  summary: { done: number; total: number; message?: string };
  artifacts: Record<string, string>;
}

export interface LabJobSpec {
  kind: string;
  label?: string;
  default?: Record<string, string>;
}

export interface LabEngine {
  path: string;
  found: boolean;
  source: string;
}

export interface LabCatalog {
  jobs: LabJobSpec[];
  engines: Record<string, LabEngine>;
  connections?: { id: string; label: string; implementation: string; environment: string; knowledge: string; host: string }[];
}

/** Server-sent events as a typed async iterator; the one frame parser for the job feed and the raw transcript. */
export async function* sseJson<T>(url: string, signal?: AbortSignal): AsyncGenerator<T> {
  const res = await apiFetch(url, { signal, credentials: 'same-origin' }, 60 * 60_000);
  if (!res.ok || !res.body) throw new Error(`${res.status} SSE failed`);
  const reader = res.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      let sep: number;
      while ((sep = buffer.indexOf('\n\n')) >= 0) {
        const block = buffer.slice(0, sep);
        buffer = buffer.slice(sep + 2);
        for (const line of block.split('\n')) {
          if (!line.startsWith('data: ')) continue;
          yield JSON.parse(line.slice(6)) as T;
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}

export function streamLabEvents(jobId: string, signal?: AbortSignal): AsyncGenerator<LabEvent> {
  return sseJson<LabEvent>(`/chess/lab/jobs/${jobId}/events`, signal);
}
