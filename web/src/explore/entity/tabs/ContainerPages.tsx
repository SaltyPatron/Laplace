import { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Muted, Panel } from '@ui';
import { useAppStore } from '../../../store';
import { useExploreStore } from '../../store';
import { exploreContainers } from '../../api';
import { GatePrompt } from '../../components/GatePrompt';
import { EntityLink } from '../../components/EntityLink';
import styles from '../EntityDetail.module.css';

const size = 50;
const hops = 3;
type Page = Awaited<ReturnType<typeof exploreContainers>>['containers'];

export function ContainerPages({id}: {id:string}) {
  const tenant = useAppStore(s => s.tenant);
  const authority = useAppStore(s => s.authorityRevision);
  return <ContainerScope key={JSON.stringify([tenant,authority,id])} tenant={tenant} id={id}/>;
}

function ContainerScope({id,tenant}: {id:string;tenant:string}) {
  const [params,setParams] = useSearchParams();
  const requested = Number(params.get('container_offset'));
  const offset = Number.isSafeInteger(requested) && requested >= 0 ? requested : 0;
  const [page,setPage] = useState<Page | null>(null);
  const [problem,setProblem] = useState('');
  const [attempt,setAttempt] = useState(0);
  const [busy,setBusy] = useState(false);
  const request = useRef<AbortController | null>(null);
  const start = page?.offset ?? 0;
  const count = page?.containers.length ?? 0;
  const end = start + count;
  const total = page?.total_count;
  const current = page && start === offset;
  const hasNext = count > 0 && (total == null ? count === size : end < total);

  useEffect(() => {
    setProblem('');
    setBusy(false);
    return () => request.current?.abort();
  }, [offset]);

  async function read() {
    request.current?.abort();
    const ac = new AbortController();
    request.current = ac;
    setBusy(true);
    setProblem('');
    try {
      const quoteId = useExploreStore.getState().quoteId || useAppStore.getState().quoteId;
      const response = await exploreContainers(id,hops,size,{tenant,quoteId,signal:ac.signal},offset);
      if (ac.signal.aborted) return;
      const next = response.containers;
      if (next.id_hex.toLowerCase() !== id.toLowerCase() || (next.offset ?? 0) !== offset)
        throw new Error('The service returned a different subject or page.');
      if (offset && !next.containers.length && page)
        throw new Error('No further rows were returned at this offset. The collection may have changed.');
      setPage(next);
    } catch (e) {
      if (!ac.signal.aborted) setProblem(e instanceof Error ? e.message : String(e));
    } finally {
      if (!ac.signal.aborted) setBusy(false);
    }
  }

  function move(next: number) {
    const query = new URLSearchParams(params);
    if (next) query.set('container_offset',String(next));
    else query.delete('container_offset');
    setParams(query,{preventScrollReset:true});
  }

  return <Panel title="Containers">
    <div role="status">
      Up to {hops} hops · {page && <>{count ? `Rows ${start+1}–${end}` : '0 returned'} · {total == null ? 'Total unavailable' : `${total.toLocaleString()} total`}</>}
      {page && !current && ' · Showing the previous page'}
      {busy && ' · Loading…'}
    </div>
    {problem && <ErrorText role="alert">Could not load containers at offset {offset}. {problem}</ErrorText>}
    {!current && !problem && <GatePrompt key={offset+':'+attempt} serviceId="visualization.deep_export"
      label={`Read up to ${size} containers from offset ${offset}.`} onReady={read}/>}
    {problem && <Button onClick={()=>{ setProblem(''); setAttempt(a=>a+1); }}>Retry container page</Button>}
    <nav aria-label="Container pages">
      {offset > 0 && <Button variant="ghost" onClick={()=>move(0)}>First</Button>}
      {page && !current ? <Button variant="ghost" onClick={()=>move(start)}>Return to displayed page</Button>
        : current && <>
          <Button variant="ghost" disabled={start===0} onClick={()=>move(Math.max(0,start-size))}>Previous</Button>
          <Button variant="ghost" disabled={!hasNext} onClick={()=>move(end)}>Next</Button>
          {total != null && total>0 && <Button variant="ghost" disabled={end>=total} onClick={()=>move(Math.floor((total-1)/size)*size)}>Last</Button>}
        </>}
    </nav>
    {page && (count ? <ul className={styles.list}>
      {page.containers.map(c => <li key={c.entity_id_hex}>
        <EntityLink idHex={c.entity_id_hex} label={c.entity_label} /> composition tier {c.tier}
        {c.type ? <> · {c.type}</> : null} · {c.hops} hop{c.hops===1?'':'s'}
      </li>)}
    </ul> : <Muted>No containers returned at offset {start}.</Muted>)}
  </Panel>;
}
