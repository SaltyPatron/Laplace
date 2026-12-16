import { useEffect, useMemo, useRef, useState } from 'react';
import { Button, Muted, Panel, ReadStatus, useReadResource } from '@ui';
import { useAppStore } from '../../store';
import { exploreBranch, exploreParents, type BranchPage, type ParentPage } from '../api';
import { useExploreStore } from '../store';
import { useVisibleLabels } from './useVisibleLabels';
import { EntityLink } from './EntityLink';
import styles from './StoredBranch.module.css';

const size = 24;
type Direction = 'parents' | 'children';
type Page = BranchPage | ParentPage;
type Tree = {
  tenant: string;
  quoteId: string;
  render: ReturnType<typeof useVisibleLabels>;
  counts: Map<string, number>;
  update: (path: string, page?: Page) => void;
};

export function StoredBranch({ id, initial = 'children' }: { id: string; initial?: Direction }) {
  const { tenant, authorityRevision, quoteId: appQuote } = useAppStore();
  const quoteId = useExploreStore(s => s.quoteId) || appQuote;
  const [expanded, setExpanded] = useState(false);
  return <Panel title="Merkle DAG" expandable actions={
    <Button variant="ghost" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
      {expanded ? 'Close tree' : 'Explore tree'}
    </Button>
  }>
    {expanded ? <OpenTree key={JSON.stringify([tenant, authorityRevision, quoteId, id, initial])}
      id={id} initial={initial} tenant={tenant} quoteId={quoteId} />
      : <Muted>Follow ordered parts down to characters, or trace shared handles back to their parents.</Muted>}
  </Panel>;
}

function OpenTree({ id, initial, tenant, quoteId }: { id: string; initial: Direction; tenant: string; quoteId: string }) {
  const [direction, setDirection] = useState(initial);
  const [maxTier, setMaxTier] = useState(7);
  const render = useVisibleLabels(tenant, maxTier);
  const [pages, setPages] = useState<Map<string, Page>>(() => new Map());
  const update = useMemo(() => (path: string, page?: Page) => {
    setPages(old => {
      if (old.get(path) === page) return old;
      const next = new Map(old);
      if (page) next.set(path, page);
      else next.delete(path);
      return next;
    });
  }, []);
  const counts = useMemo(() => {
    const totals = new Map<string, number>();
    const count = (id: string, n: number) => totals.set(id, (totals.get(id) ?? 0) + n);
    for (const page of pages.values()) {
      if ('vertices' in page) for (const v of page.vertices) count(v.child_id_hex, v.run_length);
      else for (const parent of page.parent_ids) count(parent, 1);
    }
    return totals;
  }, [pages]);
  const shared = [...counts.values()].filter(n => n > 1).length;
  return <>
      <div className={styles.summary}>
        <code title={id}>{id}</code>
        <Muted>{counts.size.toLocaleString()} distinct handles · {shared.toLocaleString()} repeated in view</Muted>
      </div>
      <div className={styles.pager}>
        <Button variant="ghost" aria-pressed={direction === 'children'} onClick={() => setDirection('children')}>↓ Children</Button>
        <Button variant="ghost" aria-pressed={direction === 'parents'} onClick={() => setDirection('parents')}>↑ Parents</Button>
        <label>Preview text through tier <input type="number" min={0} max={32767} defaultValue={maxTier}
          onKeyDown={e => { if (e.key === 'Enter') e.currentTarget.blur(); }}
          onBlur={e => {
            if (e.currentTarget.value && e.currentTarget.checkValidity()) setMaxTier(e.currentTarget.valueAsNumber);
            else e.currentTarget.value = String(maxTier);
          }} /></label>
        <Muted>Up to 128 direct parts · filenames at any tier</Muted>
        {render.failure && <Button variant="ghost" onClick={render.retry}>Labels unavailable · Retry</Button>}
      </div>
      <div className={styles.viewport}>
        <Branch key={direction} direction={direction} id={id} path={direction + '/' + id}
          tree={{ tenant, quoteId, counts, update, render }} />
      </div>
  </>;
}

function Branch({ id, direction, path, tree }: { id: string; direction: Direction; path: string; tree: Tree }) {
  const { tenant, quoteId } = tree;
  const [offset, setOffset] = useState(0);
  const page = useReadResource<Page>({
    key: JSON.stringify(['stored-branch', direction, tenant, quoteId, id, offset, size]),
    read: signal => (direction === 'parents' ? exploreParents : exploreBranch)(id, offset, size, { signal, tenant, quoteId }),
  });
  const data = page.data;
  const update = tree.update;
  useEffect(() => {
    update(path, data ?? undefined);
    return () => update(path);
  }, [path, data, update]);
  const total = data && 'total' in data ? data.total : 0;
  const last = Math.max(0, Math.ceil(total / size) - 1);
  return <div className={styles.branch} data-parent={id} data-direction={direction}>
    <ReadStatus label="Stored vertices" resource={page} />
    {page.error && <Button variant="ghost" onClick={() => void page.refresh()}>Retry branch</Button>}
    {offset > 0 && !data && <Button variant="ghost" onClick={() => setOffset(0)}>First page</Button>}
    {data && ('parent_ids' in data ? <>
      {(data.has_more || offset > 0) && <div className={styles.pager}>
        <Button variant="ghost" disabled={!offset} onClick={() => setOffset(offset - size)}>Previous parents</Button>
        <Muted>{offset + 1}–{offset + data.parent_ids.length}</Muted>
        <Button variant="ghost" disabled={!data.has_more} onClick={() => setOffset(offset + size)}>Next parents</Button>
      </div>}
      {!data.parent_ids.length && <Muted>No stored parents.</Muted>}
      <ol className={styles.list}>
        {data.parent_ids.map(parent => <Occurrence key={parent} id={parent} path={path + '/up/' + parent} tree={tree} />)}
      </ol>
    </> : total === 0 ? <Muted>No stored children.</Muted> : <>
      {total > size && <div className={styles.pager}>
        <Button variant="ghost" disabled={!offset} onClick={() => setOffset(offset - size)}>Previous</Button>
        <label>Page <input key={offset} type="number" min={1} max={last + 1}
          defaultValue={1 + offset / size} onKeyDown={event => {
            if (event.key === 'Enter' && event.currentTarget.checkValidity() && event.currentTarget.value)
              setOffset((event.currentTarget.valueAsNumber - 1) * size);
          }} /> of {(last + 1).toLocaleString()}</label>
        <Button variant="ghost" disabled={offset === last * size} onClick={() => setOffset(offset + size)}>Next</Button>
        <Button variant="ghost" disabled={offset === last * size} onClick={() => setOffset(last * size)}>Last page</Button>
        <Muted>{total.toLocaleString()} vertices</Muted>
      </div>}
      <ol className={styles.list}>
        {data.vertices.map(v => {
          const key = [path, v.tier, v.ordinal, v.child_id_hex].join('/');
          return <Occurrence key={key} id={v.child_id_hex} vertex={v} path={key} tree={tree} />;
        })}
      </ol>
    </>)}
  </div>;
}

function Occurrence({ id, vertex, path, tree }: {
  id: string; vertex?: BranchPage['vertices'][number]; path: string; tree: Tree;
}) {
  const [expanded, setExpanded] = useState<Direction>();
  const row = useRef<HTMLDivElement>(null);
  const { watch, labels } = tree.render;
  useEffect(() => { if (row.current) return watch(row.current); }, [watch]);
  const run = vertex?.run_length ?? 1;
  const n = tree.counts.get(id) ?? run;
  const label = labels[id];
  const name = label ? (label.trim() ? label : JSON.stringify(label)) : id.slice(0, 12);
  return <li>
    <div ref={row} className={styles.row} data-shared={n > 1} data-id={id}>
      <button type="button" className={styles.toggle} aria-expanded={expanded === 'children'} title="Show children"
        aria-label={(expanded === 'children' ? 'Collapse ' : 'Expand ') + (vertex?.ordinal ?? 'children of') + ' ' + name}
        onClick={() => setExpanded(expanded === 'children' ? undefined : 'children')}>{expanded === 'children' ? '−' : '↓'}</button>
      <button type="button" className={styles.toggle} aria-expanded={expanded === 'parents'} title="Show parents"
        aria-label={(expanded === 'parents' ? 'Hide parents of ' : 'Show parents of ') + name}
        onClick={() => setExpanded(expanded === 'parents' ? undefined : 'parents')}>{expanded === 'parents' ? '−' : '↑'}</button>
      {vertex && <small title={'Placement tier ' + vertex.tier + ', flags ' + vertex.flags}>T{vertex.tier} · {vertex.ordinal}</small>}
      <EntityLink idHex={id} label={name} />
      {label && <code title={id}>{id.slice(0, 10)}</code>}
      {run > 1 && <span>×{run}</span>}
      {n > 1 && <strong title={id}>{n.toLocaleString()} occurrences</strong>}
    </div>
    {expanded && <Branch key={expanded} direction={expanded} id={id} path={path + '/' + expanded} tree={tree} />}
  </li>;
}
