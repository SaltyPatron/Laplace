import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Button, ConsensusBadge, ErrorText, Muted, Panel, Stack } from '@ui';
import { useAppStore } from '../../../store';
import { exploreMembers, explorePeers } from '../../api';
import { useExploreStore } from '../../store';
import { EntityLink } from '../../components/EntityLink';
import { GatePrompt } from '../../components/GatePrompt';
import styles from '../EntityDetail.module.css';

type Member = Awaited<ReturnType<typeof exploreMembers>>['members']['members'][number];
type Peer = Awaited<ReturnType<typeof explorePeers>>['peers']['peers'][number];
type Links<T> = {
  id_hex: string;
  rows: T[];
  limit?: number | null;
  truncated?: boolean | null;
  peer_scope?: string | null;
};

const size = 100;

function LinkPages<T>({ title, idHex, fetchLinks, render }: {
  title: 'Members' | 'Peers';
  idHex: string;
  fetchLinks: (limit: number, signal: AbortSignal) => Promise<Links<T>>;
  render: (item: T) => ReactNode;
}) {
  const [params, setParams] = useSearchParams();
  const kind = title.toLowerCase();
  const requested = Number(params.get(kind + 'Page'));
  const offset = params.get('linksOf') === idHex && Number.isSafeInteger(requested)
    && requested > 0 && requested * size < 2147483647 ? (requested - 1) * size : 0;
  const [result, setResult] = useState<Links<T>>();
  const [all, setAll] = useState(false);
  const [problem, setProblem] = useState<string>();
  const [attempt, setAttempt] = useState(0);
  const active = useRef<AbortController | null>(null);
  const limit = all ? -1 : offset + size;
  const needRead = !result || (all ? result.limit !== -1 : result.truncated && result.rows.length < limit);

  useEffect(() => {
    setProblem(undefined);
    return () => active.current?.abort();
  }, [limit]);

  function go(start: number) {
    const next = new URLSearchParams(params);
    if (next.get('linksOf') !== idHex) {
      next.delete('membersPage');
      next.delete('peersPage');
    }
    next.set('linksOf', idHex);
    next.set(kind + 'Page', String(start / size + 1));
    setParams(next, { preventScrollReset: true });
  }

  async function read() {
    active.current?.abort();
    const ac = new AbortController();
    active.current = ac;
    try {
      const data = await fetchLinks(limit, ac.signal);
      if (ac.signal.aborted) return;
      if (data.id_hex.toLowerCase() !== idHex.toLowerCase() || data.limit !== limit ||
        typeof data.truncated !== 'boolean' || (data.truncated && data.rows.length !== limit) ||
        (limit >= 0 && data.rows.length > limit) || (title === 'Peers' && !data.peer_scope))
        throw new Error('The server did not confirm the requested link coverage.');
      setResult(data);
      setProblem(undefined);
    } catch (e) {
      if (!ac.signal.aborted) setProblem(e instanceof Error ? e.message : String(e));
    }
  }

  const length = result?.rows.length ?? 0;
  const start = needRead && offset >= length ? Math.max(0, length - size) : offset;
  const page = result?.rows.slice(start, start + size) ?? [];
  return <Panel title={title}>
    <Stack gap={2}>
      <Muted>{title === 'Members' ? 'Incoming claims' :
        result?.peer_scope ?? 'Attested links ranked by confidence, then unscored containers'}</Muted>
      {problem ? <ErrorText>Could not read {kind}. {problem}{' '}
        <Button variant="ghost" onClick={() => { setProblem(undefined); setAttempt(a => a + 1); }}>Retry {kind}</Button>
        {all && <Button variant="ghost" onClick={() => setAll(false)}>Keep loaded {kind}</Button>}
      </ErrorText> : needRead && <GatePrompt key={limit + ':' + attempt} serviceId="visualization.deep_export"
        label={all ? `Read all ${kind}.` : `Read up to ${limit.toLocaleString()} ${kind}.`} onReady={read} />}
      {result && <>
        <Muted>{page.length ? `${title} ${start + 1}–${start + page.length}` : title} · {length.toLocaleString()} links loaded
          {result.truncated ? ' · more available' : ' · complete'}</Muted>
        <nav className={styles.filterBar} aria-label={title + ' pages'}>
          <Button variant="ghost" disabled={!offset} onClick={() => go(Math.max(0, offset - size))}>Previous</Button>
          <Button variant="ghost" disabled={!!needRead || (!result.truncated && offset + size >= length)}
            onClick={() => go(offset + size)}>Next</Button>
          {result.truncated && !needRead && <Button variant="ghost" onClick={() => setAll(true)}>Load all {kind}</Button>}
        </nav>
        {page.length ? <ul className={styles.list}>
          {page.map((row, i) => <li key={start + i}>{render(row)}</li>)}
        </ul> : <Muted>{length ? 'No links on this page.' : 'No links recorded.'}</Muted>}
      </>}
      {!result && offset > 0 && <Button variant="ghost" onClick={() => go(0)}>First page</Button>}
    </Stack>
  </Panel>;
}

export function LinksTab({ idHex }: { idHex: string }) {
  function options(signal: AbortSignal) {
    const { tenant, quoteId } = useAppStore.getState();
    return { tenant, quoteId: useExploreStore.getState().quoteId || quoteId, signal };
  }
  return <Stack gap={4}>
    <LinkPages<Member> title="Members" idHex={idHex} fetchLinks={async (limit, signal) => {
      const { members } = await exploreMembers(idHex, limit, options(signal));
      return { ...members, rows: members.members };
    }} render={m => <>
      <EntityLink idHex={m.member_id_hex} label={m.member_label} /> ({m.kind}){' '}
      <ConsensusBadge mu={m.eff_mu} witnesses={m.witnesses} tone="explore" />
    </>} />
    <LinkPages<Peer> title="Peers" idHex={idHex} fetchLinks={async (limit, signal) => {
      const { peers } = await explorePeers(idHex, limit, options(signal));
      return { ...peers, rows: peers.peers };
    }} render={p => <>
      {p.peer_id_hex ? <EntityLink idHex={p.peer_id_hex} label={p.peer} /> : p.peer}
      {p.route === 1 ? ' · Container' : ` · ${p.kind} · ${p.strength?.toFixed(2) ?? 'Unscored'}`}
    </>} />
  </Stack>;
}
