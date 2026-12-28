import { ClaimFeedback } from './ClaimFeedback';
import { vertexContext } from '../data/occurrence';
import { lazy, Suspense, useId, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Link as RouterLink, useNavigate, useSearchParams } from 'react-router-dom';
import { PaymentRequiredError, plainMessage, requestIdOf } from '../api/client';
import { GatePrompt } from '../explore/components/GatePrompt';
import { useExploreStore } from '../explore/store';
import { readCompleteMeanings, readFacet, readIdentity, FacetUnavailable } from '../data/facets';
import { StrandList } from '../domain/Strand/StrandList';
import { useAppStore } from '../store';
import { useReadResource } from '../ui/hooks/useReadResource';
import { ErrorText, LoadingText } from '../ui/primitives/Text';
import { Button } from '../ui/primitives/Button';
import { Select } from '../ui/primitives/Select';
import { Tab, TabList } from '../ui/primitives/Tabs';
import { UnstyledButton } from '../ui/primitives/UnstyledButton';
import { useEntityLabels } from '../shell/inspector';
import { StoredBranch } from '../explore/components/StoredBranch';
import { lensesFor, type FacetLens, type LensDef, type VisualLens } from './registry';
import styles from './SubjectView.module.css';

/** Inspection reads may require a quote where billing is enforced; the explore quote takes precedence. */
function useQuote() {
  const appQuote = useAppStore((s) => s.quoteId);
  const exploreQuote = useExploreStore((s) => s.quoteId);
  return exploreQuote || appQuote;
}

function ExtendedMeanings({ id, lens }: { id: string; lens: FacetLens }) {
  const { tenant } = useAppStore();
  const quoteId = useQuote();
  const [open, setOpen] = useState(false);
  const read = useReadResource({
    enabled: open, key: JSON.stringify(['expanded-meanings', id, tenant, quoteId]),
    read: signal => readCompleteMeanings(id, { tenant, quoteId, signal }, 2),
  });
  return <details onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>Compare readings with a second round of relationships</summary>
    {open && (read.error instanceof PaymentRequiredError
      ? <GatePrompt serviceId="inspect" label="Reading this view uses the inspection service." onReady={() => void read.reload()} />
      : read.error
        ? <ErrorText requestId={requestIdOf(read.error)}>{plainMessage(read.error)} <Button onClick={() => void read.reload()}>Try again</Button></ErrorText>
        : read.data
          ? <StrandList subjectId={id} subjectLabel={read.data.entity.label} strands={read.data.items} groupByKind={lens.groupByKind} empty={lens.empty} />
          : <LoadingText>Reading relationships…</LoadingText>)}
  </details>;
}

function FacetBody({ id, lens, identityError }: {
  id: string; lens: FacetLens; identityError: unknown;
}) {
  const { tenant } = useAppStore();
  const quoteId = useQuote();
  const [params, setParams] = useSearchParams();
  const [localCursor, setLocalCursor] = useState<string | null>(null);
  const [complete, setComplete] = useState(false);
  const isParent = lens.facet === 'appears-in';
  const isRelation = lens.facet === 'next-to' || lens.facet === 'occurs-with';
  const limit = isParent ? 50 : 100;
  const offsetKey = isParent ? 'parentOffset' : 'relationOffset';
  const subjectKey = isParent ? 'parentOf' : 'relationOf';
  const offset = params.get(offsetKey);
  const page = (isParent || (isRelation && params.get('relation') === lens.facet))
    && params.get(subjectKey) === id && offset && /^[1-9]\d{0,9}$/.test(offset)
    && Number(offset) <= 2147483647 - limit - Number(isRelation) ? offset : null;
  const cursor = localCursor ?? page;
  function goToOffset(value: number) {
    const next = new URLSearchParams(params);
    if (value > 0) {
      next.set(subjectKey, id);
      next.set(offsetKey, String(value));
      if (isRelation) next.set('relation', lens.facet);
    } else {
      next.delete(subjectKey);
      next.delete(offsetKey);
      if (isRelation) next.delete('relation');
    }
    setParams(next);
  }
  const [prevCursors, setPrevCursors] = useState<(string | null)[]>([]);
  const read = useReadResource({
    key: JSON.stringify(['facet', id, lens.facet, cursor, tenant, quoteId, complete]),
    read: (signal) => complete ? readCompleteMeanings(id, { tenant, quoteId, signal }, 1)
      : readFacet(id, lens.facet, { limit, ...(cursor ? { cursor } : {}) }, { tenant, quoteId, signal }),
  });
  if (read.error instanceof FacetUnavailable) return <p className={styles.note}>This view needs a backend read that is not deployed yet.</p>;
  if (read.error instanceof PaymentRequiredError) return <GatePrompt serviceId="inspect" label="Reading this view uses the inspection service." onReady={() => void read.reload()} />;
  if (read.error) {
    const request = requestIdOf(read.error);
    if (read.error === identityError || (request && request === requestIdOf(identityError))) return null;
    return <ErrorText requestId={request}>{plainMessage(read.error)}
      {page && <UnstyledButton className={styles.link} onClick={() => goToOffset(Number(page) - limit)}>Previous page</UnstyledButton>}  <UnstyledButton className={styles.link} onClick={() => void read.reload()}>Try again</UnstyledButton></ErrorText>;
  }
  if (!read.data) {
    if (read.status === 'cancelled') return <p className={styles.note}>Read stopped. <UnstyledButton className={styles.link} onClick={() => void read.reload()}>Read again</UnstyledButton></p>;
    return <LoadingText>Reading…</LoadingText>;
  }
  const facet = read.data;
  const hasPaging = page != null || prevCursors.length > 0 || facet.cursor != null;
  return <>
    <p className={styles.summary}>
      {facet.relationPage ? facet.relationPage.groups.map(({ label, count, more }) => {
        const start = facet.relationPage!.offset;
        if (!count) return start ? `${label} · no further peers` : `${label} · 0 peers`;
        return `${label} · ${start + 1}–${start + count} ${more ? 'of unknown total' : 'of ' + (start + count)} peers`;
      }).join('  /  ') : facet.total != null ? `${facet.total.toLocaleString()} ${facet.total === 1 ? 'result' : 'results'}` : `${facet.items.length.toLocaleString()}+ results`}
      {facet.sources.length > 0 && ` · from ${facet.sources.length} ${facet.sources.length === 1 ? 'source' : 'sources'}`}
    </p>
    {lens.facet === 'appears-in' && <p className={styles.note}>Direct parents · one hop · {limit} per page</p>}
    {facet.canReadAll
      ? <Button variant="ghost" onClick={() => setComplete(true)}>Load all incoming and outgoing claims and evidence</Button>
      : facet.truncated && <p className={styles.note}>{facet.cursor ? 'Additional results are available.' : 'Partial results. This read has no next page.'}</p>}
    <StrandList subjectId={id} subjectLabel={facet.entity.label} strands={facet.items} groupByKind={lens.groupByKind} empty={lens.empty} />
    {lens.facet === 'means' && <ExtendedMeanings id={id} lens={lens} />}
    {hasPaging && <div className={styles.pager}>
      <Button variant="ghost" disabled={!page && prevCursors.length === 0} onClick={() => {
        if (!localCursor && page) return goToOffset(Number(page) - limit);
        const previous = prevCursors[prevCursors.length - 1] ?? null;
        setPrevCursors((stack) => stack.slice(0, -1));
        setLocalCursor(previous);
      }}>Previous</Button>
      <Button variant="ghost" disabled={!facet.cursor} onClick={() => {
        if (!facet.cursor) return;
        if ((isParent || isRelation) && !localCursor && facet.cursor === String(Number(page) + limit))
          return goToOffset(Number(facet.cursor));
        setPrevCursors((stack) => [...stack, localCursor]);
        setLocalCursor(facet.cursor);
      }}>Next</Button>
    </div>}
  </>;
}

// Component constructors only. Each mounted lens reads its own data.
const visualCache = new Map<string, ReturnType<typeof lazy>>();
function VisualBody({ id, lens }: { id: string; lens: VisualLens }) {
  const Component = useMemo(() => {
    let component = visualCache.get(lens.id);
    if (!component) { component = lazy(lens.load); visualCache.set(lens.id, component); }
    return component as React.ComponentType<{ id: string }>;
  }, [lens]);
  return <Suspense fallback={<LoadingText>Loading view…</LoadingText>}><Component id={id} /></Suspense>;
}

export interface SubjectViewProps {
  id: string;
  /** Uncontrolled starting lens. */
  initialLens?: string;
  /** Controlled lens (e.g. kept in the page URL). */
  lens?: string;
  onLensChange?: (lens: string) => void;
  /** Lenses to leave out in this context (e.g. heavy canvases in a narrow drawer). */
  exclude?: string[];
}

/** Any entity, seen through its lenses. Used by the inspector drawer and the entity page. */
export function SubjectView({ id, initialLens = 'means', lens: controlled, onLensChange, exclude = [] }: SubjectViewProps) {
  const { tenant, authorityRevision } = useAppStore();
  const quoteId = useQuote();
  const navigate = useNavigate();
  const remember = useEntityLabels((s) => s.remember);
  const [own, setOwn] = useState(initialLens);
  const [retry, setRetry] = useState(0);
  const active = controlled ?? own;
  const identity = useReadResource({ enabled: active !== 'graph', key: JSON.stringify(['identity', id, tenant, quoteId]),
    read: async (signal) => { const value = await readIdentity(id, { tenant, quoteId, signal }); signal.throwIfAborted(); if (value.ref.label) remember(id, value.ref.label); return value; } });
  const lenses: LensDef[] = lensesFor(identity.data?.ref ?? null, active).filter((l) => !exclude.includes(l.id));
  const current = lenses.find((l) => l.id === active) ?? lenses[0];
  const choose = (next: string) => { if (onLensChange) onLensChange(next); else setOwn(next); };
  const tabsId = useId();
  const tabList = useRef<HTMLDivElement>(null);
  const showViews = !identity.data || identity.data.exists;
  useLayoutEffect(() => {
    const rail = tabList.current;
    if (!rail) return;
    function revealSelected() {
      const activeTab = rail?.querySelector<HTMLElement>('[aria-selected="true"]');
      if (!rail || !activeTab || !rail.clientWidth) return;
      const bounds = rail.getBoundingClientRect();
      const tab = activeTab.getBoundingClientRect();
      if (tab.left < bounds.left) rail.scrollLeft += tab.left - bounds.left;
      else if (tab.right > bounds.right) rail.scrollLeft += tab.right - bounds.right;
    }
    const observer = new ResizeObserver(revealSelected);
    observer.observe(rail);
    revealSelected();
    return () => observer.disconnect();
  }, [showViews, current.id, lenses.length]);
  const stmt = identity.data?.statement;
  const bankEntries = Object.entries(identity.data?.banks ?? {});
  const unwitnessedQuery = identity.data?.ref.label && !identity.data.ref.label.startsWith('Entity · ')
    ? identity.data.ref.label
    : id;
  return <div className={styles.subject}>
    {identity.data && <p className={styles.identity}>
      Entity <code>{id}</code>{identity.data.ref.kind ? ` · ${identity.data.ref.kind}` : ''}{identity.data.size != null ? ` · ${identity.data.size} parts` : ''}
      {identity.data.highwayList ? ` · highway:${identity.data.highwayList}` : ''}
      {identity.data.hilbert ? ` · hilbert ${identity.data.hilbert}` : ''}
      {bankEntries.length > 0 ? ` · ${bankEntries.map(([k, v]) => `${k}=${v}`).join(' · ')}` : ''}
    </p>}
    {identity.data && <div className={styles.pager}>
      <Button data-return-key={`ask-${id}`} variant="ghost" size="sm" onClick={() => {
        if (!identity.data) return;
        useAppStore.getState().setExploreSeedPrompt(
          identity.data.ref.label ? `What is "${identity.data.ref.label}" (entity ${id})?` : `What is entity ${id}?`,
        );
        navigate('/chat', { state: { subject: id, revision: useAppStore.getState().authorityRevision } });
      }}>Ask about it</Button>
      <RouterLink data-return-key={`api-${id}`} state={{subject:id,revision:useAppStore.getState().authorityRevision}} to={`/developers?id=${id}`}>API read &amp; JSON</RouterLink>
      <RouterLink data-return-key={'mesh-' + id} to={`/explore/mesh/${id}`}>Mesh</RouterLink>
      <RouterLink to={`/explore/shape?x=${id}&y=`}>Compare shape</RouterLink>
    </div>}
    {identity.data?.exists && <details>
      <summary>Physicalities and ordered parts</summary>
      {identity.data.physicalities?.length ? <ol>{identity.data.physicalities.map((p, index) =>
        <li key={index}>Tier {p.tier ?? 'unavailable'}{p.type != null && <> · Type {p.type}</>} · {p.n_constituents} parts · derived coordinates ({[p.x,p.y,p.z,p.m].join(', ')})
          {p.vertices && <ol>{p.vertices.map(part =>
            <li key={part.ordinal} value={part.ordinal}><RouterLink to={`/explore/entity/${part.child_id_hex}`}>{part.child_label || part.child_id_hex}</RouterLink> × {part.run_length} · {vertexContext(part.flags)}</li>)}</ol>}
        </li>)}</ol>
        : <p>No physicality rows supplied by this read.</p>}
      <p>Open Appears in to inspect the position and role in a parent path.</p>
      {!identity.data.physicalities?.some(p => p.vertices) && <>
      {(identity.data.physicalities?.length ?? 0) > 1 && <p>Vertices are shown as returned. The read does not identify their individual parent paths.</p>}
      {identity.data.constituents?.length ? <ol>{identity.data.constituents.map((part, index) =>
        <li key={index} value={part.ordinal}><RouterLink to={`/explore/entity/${part.child_id_hex}`}>{part.child_label || part.child_id_hex}</RouterLink> × {part.run_length} · {vertexContext(part.flags)}</li>)}</ol>
        : <p>No ordered parts supplied.</p>}
      </>}
    </details>}
    {stmt && stmt.parts.length > 0 && (
      <section className={styles.panel} aria-label="Statement composition">
        <p className={styles.summary}>
          <strong>Statement</strong>
          {stmt.confidence != null && stmt.matches > 0
            ? ` · confidence ${(stmt.confidence * 100).toFixed(1)}% · rating ${(stmt.rating ?? 1500).toFixed(0)} ± ${((stmt.deviation ?? 350) * 2).toFixed(0)} · ${stmt.witnesses.toLocaleString()} ${stmt.witnesses === 1 ? 'witness' : 'witnesses'} (${stmt.matches.toLocaleString()} ${stmt.matches === 1 ? 'game' : 'games'})`
            : ' · recorded composition'}
        </p>
        <p>
          {stmt.parts.map((part, idx) => (
            <span key={`${part.id}-${idx}`}>
              {idx > 0 ? ' · ' : ''}
              <small>{part.role}: </small>
              <RouterLink to={`/explore/entity/${part.id}`}>{part.label}</RouterLink>
              {part.gloss ? ` (${part.gloss})` : ''}
            </span>
          ))}
        </p>
        {identity.data?.exists && stmt.matches > 0 && <ClaimFeedback key={JSON.stringify([id,authorityRevision,stmt.parts])} id={id} parts={stmt.parts}/>}
      </section>
    )}
    {identity.data && !identity.data.exists && <div className={styles.note} role="status">
      <p>
        This address is not recorded in the substrate yet (computed composition only). Calculating an identity does not establish recorded knowledge.
      </p>
      <p>
        <RouterLink to={`/explore?q=${encodeURIComponent(unwitnessedQuery)}`}>Search near neighbors &amp; variants</RouterLink>
        {' · '}
        <RouterLink to={`/proof?q=${encodeURIComponent(unwitnessedQuery)}`}>Demonstrate label text</RouterLink>
      </p>
    </div>}
    {identity.error && !(identity.error instanceof PaymentRequiredError) && <ErrorText requestId={requestIdOf(identity.error)}>{plainMessage(identity.error)} <UnstyledButton className={styles.link} onClick={() => {
      void identity.reload();
      setRetry(value => value + 1);
    }}>Try again</UnstyledButton></ErrorText>}
    {showViews && <>
      <div className={styles.switcher}>
        <label className={styles.compact}>View
          <Select aria-label="Views of this subject" value={current.id} aria-controls={`${tabsId}-panel`}
            onChange={e => choose(e.target.value)}>
            {lenses.map(l => <option key={l.id} value={l.id}>{l.label}</option>)}
          </Select>
        </label>
        <TabList ref={tabList} aria-label="Views of this subject" className={styles.tabs} onKeyDown={event => {
          if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
          event.preventDefault();
          const buttons = [...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="tab"]')];
          const index = buttons.indexOf(event.target as HTMLButtonElement);
          const next = event.key === 'Home' ? 0 : event.key === 'End' ? buttons.length - 1
            : (index + (event.key === 'ArrowRight' ? 1 : -1) + buttons.length) % buttons.length;
          buttons[next].focus();
        }}>
        {lenses.map((l) => <Tab key={l.id} id={`${tabsId}-${l.id}`} selected={l.id === current.id}
          aria-controls={`${tabsId}-panel`} className={styles.tab} onClick={() => choose(l.id)} title={l.question}>{l.label}</Tab>)}
        </TabList>
      </div>
      <section role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-${current.id}`} aria-label={current.label} className={styles.panel}>
        <p className={styles.question}>{current.question}</p>
        {current.id === 'made-of' && <StoredBranch key={id} id={id} />}
        {current.id === 'appears-in' && <StoredBranch key={id} id={id} initial="parents" />}
        {current.kind === 'facet'
          ? <FacetBody key={`${id}-${current.id}-${retry}`} id={id} lens={current} identityError={identity.error} />
          : <VisualBody key={`${id}-${current.id}`} id={id} lens={current} />}
      </section>
    </>}
  </div>;
}
