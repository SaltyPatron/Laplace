import { Fragment, useEffect, useState } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { WorldLink as RouterLink } from '../../world/WorldLink';
import { changeWorld } from '../../world/context';
import { useRouteText } from '../../layout/useRouteText';
import { Button, ErrorText, Input, LoadingText, Muted, Panel, useReadResource } from '@ui';
import { exploreMatchup, exploreResponseField, exploreLexicon } from '../../query/api';
import type { Matchup, MatchupSide, ResponseField, ResponseFieldEntry, LexiconReading, TapeRow } from '../../query/types';
import { useExploreStore } from '../store';
import { useAppStore } from '../../store';
import { useEntityLabels } from '../../shell/inspector';
import { PaymentRequiredError } from '../../api/client';
import { GatePrompt } from '../components/GatePrompt';
import styles from './MatchupView.module.css';

const HEX_ID_RE = /^[a-f0-9]{32}$/i;

function useComparisonScope() {
  const tenant = useAppStore(s => s.tenant);
  const appQuote = useAppStore(s => s.quoteId);
  const exploreQuote = useExploreStore(s => s.quoteId);
  return { tenant, quoteId: exploreQuote || appQuote };
}

/**
 * Head-to-head of two entities: their meanings and usage, and the verdict path between them.
 */
export function MatchupView({ selectedId, embedded = false }: { selectedId?: string; embedded?: boolean } = {}) {
  const routeX = useRouteText('/explore/matchup/:x/:y', 'x');
  const routeY = useRouteText('/explore/matchup/:x/:y', 'y');
  const location = useLocation();
  const [params, setParams] = useSearchParams();
  const queryX = params.get('x') ?? '';
  const queryY = params.get('y') ?? '';
  const x = selectedId ?? (routeX || queryX);
  const y = embedded ? params.get('other') ?? '' : (routeY || queryY);
  const nav = useNavigate();
  const { tenant, quoteId } = useComparisonScope();
  const knownSelectedLabel = useEntityLabels((s) => (selectedId ? s.labels[selectedId.toLowerCase()] : undefined));

  const [xInput, setXInput] = useState(x);
  const [yInput, setYInput] = useState(y);
  useEffect(() => {
    setXInput(x);
    setYInput(y);
  }, [x, y]);

  const [data, setData] = useState<Matchup | null>(null);
  const [responseField, setResponseField] = useState<ResponseField | null>(null);
  const [responseError, setResponseError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [retry, setRetry] = useState(0);
  const [gated, setGated] = useState(false);

  useEffect(() => {
    if (!x || !y) return;
    let stale = false;
    const controller = new AbortController();
    setLoading(true);
    setError(null);
    setData(null);
    setResponseField(null);
    setResponseError(null);
    setGated(false);

    const opts = { tenant, quoteId, signal: controller.signal };
    exploreMatchup(x, y, opts)
      .then((m) => {
        if (stale) return;
        for (const [requested, returned] of [[x, m.x.id], [y, m.y.id]]) {
          if (!HEX_ID_RE.test(returned) ||
              (HEX_ID_RE.test(requested) && requested.toLowerCase() !== returned.toLowerCase()))
            throw new Error('Comparison returned a different subject. Check the selected IDs and try again.');
        }
        setData(m);
        if (!embedded && HEX_ID_RE.test(x) && m.x.label && m.x.label.length <= 120) {
          setXInput((prev) => (prev.toLowerCase() === m.x.id.toLowerCase() ? m.x.label : prev));
        }
        if (HEX_ID_RE.test(y) && m.y.label && m.y.label.length <= 120) {
          setYInput((prev) => (prev.toLowerCase() === m.y.id.toLowerCase() ? m.y.label : prev));
        }
        exploreLexicon(m.x.id, m.y.id, opts, 1)
          .then((field) => { if (!stale) setResponseField(field); })
          .catch((e) => { if (!stale) setResponseError(e instanceof Error ? e.message : String(e)); });
      })
      .catch((e) => {
        if (stale) return;
        if (e instanceof PaymentRequiredError) setGated(true);
        else setError(e instanceof Error ? e.message : String(e));
      })
      .finally(() => { if (!stale) setLoading(false); });

    return () => { stale = true; controller.abort(); };
  }, [x, y, embedded, tenant, quoteId, retry]);

  const displayedXInput = embedded
    ? (data?.x.label || knownSelectedLabel || xInput)
    : xInput;

  const submit = () => {
    const trimmedY = yInput.trim();
    const trimmedX = xInput.trim();
    if (!trimmedX || !trimmedY) return;
    const resolvedY = (data && trimmedY === data.y.label && HEX_ID_RE.test(y)) ? data.y.id : trimmedY;
    if (embedded) {
      setParams(changeWorld(params, { other: resolvedY }), { preventScrollReset: true });
      return;
    }
    const resolvedX = (data && trimmedX === data.x.label && HEX_ID_RE.test(x)) ? data.x.id : trimmedX;
    nav(`/explore/matchup/${encodeURIComponent(resolvedX)}/${encodeURIComponent(resolvedY)}`);
  };

  return (
    <div className={styles.page}>
      {!embedded && <h2>Head-to-head comparison</h2>}
      {embedded && (data?.x.label || knownSelectedLabel) && (data?.x.label || knownSelectedLabel) !== x && (
        <Muted>Comparing <strong>{data?.x.label || knownSelectedLabel}</strong></Muted>
      )}
      <form
        className={styles.picker}
        onSubmit={(e) => { e.preventDefault(); submit(); }}
      >
        <Input aria-label="first entity" value={displayedXInput} placeholder="dog" readOnly={embedded} onChange={(e) => setXInput(e.target.value)} />
        <span className={styles.vs}>vs</span>
        <Input aria-label="second entity" value={yInput} placeholder="cat" onChange={(e) => setYInput(e.target.value)} />
        <Button type="submit" disabled={!displayedXInput.trim() || !yInput.trim()}>Compare</Button>
      </form>

      {!x || !y ? (
        <Muted className={styles.hint}>Name two entities — a word or an id — to put them head to head.</Muted>
      ) : gated ? (
        <GatePrompt serviceId="inspect" label="Head-to-head comparison over the consensus graph." onReady={() => setRetry(n => n + 1)} />
      ) : error ? (
        <ErrorText>{error}</ErrorText>
      ) : loading && !data ? (
        <LoadingText>Reading the evidence…</LoadingText>
      ) : data ? (
        <Fragment key={JSON.stringify([data.x.id, data.y.id, tenant, quoteId])}>
          <div className={styles.picker}>
            <Button variant="ghost" onClick={() => {
              if (embedded) {
                if (selectedId && params.get('peek')?.toLowerCase() === selectedId.toLowerCase()) {
                  setParams(changeWorld(params, { peek: data.y.id, other: data.x.id, answer: null }));
                } else if (location.pathname.startsWith('/explore/entity/')) {
                  const next = changeWorld(params, { selected: null, other: data.x.id, answer: null });
                  nav(`/explore/entity/${data.y.id}?${next}`);
                } else {
                  setParams(changeWorld(params, { selected: data.y.id, other: data.x.id, answer: null }));
                }
              } else {
                nav(`/explore/matchup/${encodeURIComponent(data.y.id)}/${encodeURIComponent(data.x.id)}`);
              }
            }}>Swap subjects</Button>
            <RouterLink to={`/explore/shape?x=${data.x.id}&y=${data.y.id}`}>Compare these shapes</RouterLink>
          </div>
          <Muted>One link per subject. Each reading follows its own recorded sense or definition.</Muted>
          {responseError && <ErrorText>{responseError}</ErrorText>}
          <div className={styles.tale}>
            <SideCard side={data.x} align="left" readings={responseField?.readings?.filter(row => row.side === 1)} readingError={responseError} />
            <div className={styles.center}>
              <span className={styles.vsBig}>vs</span>
              <Connections field={responseField} error={responseError} tape={data.tape} />
            </div>
            <SideCard side={data.y} align="right" readings={responseField?.readings?.filter(row => row.side === 2)} readingError={responseError} />
          </div>
          <ExtendedComparison data={data} />
          <SupportingRecords x={data.x.id} y={data.y.id} />
          <details><summary>Direct claim overlap</summary><Tape tape={data.tape} xLabel={data.x.label} yLabel={data.y.label} /></details>
        </Fragment>
      ) : null}
    </div>
  );
}

function ExtendedComparison({ data }: { data: Matchup }) {
  const { tenant, quoteId } = useComparisonScope();
  const [open, setOpen] = useState(false);
  const full = useReadResource({
    key: JSON.stringify(['extended-comparison', data.x.id, data.y.id, tenant, quoteId]),
    enabled: open,
    read: (signal) => exploreLexicon(data.x.id, data.y.id, { tenant, quoteId, signal }, 2),
  });
  return <details onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>Explore relationships up to two links per subject</summary>
    {full.error ? <ErrorText>{full.error.message}</ErrorText> : full.data ? (
      <div className={styles.tale}>
        <SideCard side={data.x} align="left" readings={full.data.readings?.filter(r => r.side === 1)} readingError={null} />
        <Connections field={full.data} error={null} tape={data.tape} />
        <SideCard side={data.y} align="right" readings={full.data.readings?.filter(r => r.side === 2)} readingError={null} />
      </div>
    ) : <LoadingText>Reading extended relationships…</LoadingText>}
  </details>;
}

function SupportingRecords({ x, y }: { x: string; y: string }) {
  const { tenant, quoteId } = useComparisonScope();
  const [open, setOpen] = useState(false);
  const inspection = useReadResource({
    key: JSON.stringify(['comparison-inspection', x, y, tenant, quoteId]),
    enabled: open,
    read: (signal) => exploreResponseField(x, y, { tenant, quoteId, signal }),
  });
  return <details onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary>Inspect supporting records</summary>
    {open && <ResponseFieldView field={inspection.data ?? null} error={inspection.error?.message ?? null} />}
  </details>;
}

function SideCard({ side, align, readings, readingError }: { side: MatchupSide; align: 'left' | 'right'; readings?: LexiconReading[]; readingError: string | null }) {
  const facts = side.top_facts ?? [];
  const totalRecord = side.record.confirmed + side.record.contested + side.record.refuted + side.record.thin;
  return (
    <div className={`${styles.side} ${align === 'right' ? styles.right : ''}`}>
      <RouterLink className={styles.sideName} to={`/explore/entity/${side.id}`}>{side.label}</RouterLink>
      <code style={{overflowWrap:'anywhere'}}>{side.id}</code>
      {totalRecord > 0 && (
        <div className={styles.record}>
          <div className={styles.rec}><span className={`${styles.recN} ${styles.confirm}`}>{side.record.confirmed.toLocaleString()}</span><span className={styles.recLabel}>confirmed</span></div>
          {side.record.contested > 0 && <div className={styles.rec}><span className={`${styles.recN} ${styles.draw}`}>{side.record.contested.toLocaleString()}</span><span className={styles.recLabel}>contested</span></div>}
          {side.record.refuted > 0 && <div className={styles.rec}><span className={`${styles.recN} ${styles.refute}`}>{side.record.refuted.toLocaleString()}</span><span className={styles.recLabel}>refuted</span></div>}
          {side.record.thin > 0 && <div className={styles.rec}><span className={styles.recN}>{side.record.thin.toLocaleString()}</span><span className={styles.recLabel}>thin</span></div>}
        </div>
      )}
      <Readings subject={side.label} rows={readings} facts={facts} error={readingError} />
    </div>
  );
}

function Readings({ subject, rows, facts, error }: { subject: string; rows?: LexiconReading[]; facts: MatchupSide['top_facts']; error: string | null }) {
  const [count, setCount] = useState(6);
  if (error) return null;
  if (!rows) return <LoadingText>Reading meanings and usage…</LoadingText>;
  return <div className={styles.readings}>
    {rows.length > 0 ? (
      <>
        <h2>Meanings and usage</h2>
        <ol>{rows.slice(0, count).map(row => <li key={JSON.stringify([row.side, row.claim_id, row.claim_ids])}>
          <Muted>{subject}{!!row.subject_upos?.length && <> · {row.subject_upos.join(' / ')}</>} · {row.relation}</Muted>
          <p>{row.target_id ? <RouterLink to={`/explore/entity/${row.target_id}`}>{row.text}</RouterLink> : row.text}</p>
          <details><summary>Source evidence{row.witnesses != null && <> · {row.witnesses} {row.witnesses === 1 ? 'witness' : 'witnesses'}</>}</summary>
            {row.anchor_id && <p>Reading subject · <RouterLink to={`/explore/entity/${row.anchor_id}`}>{row.via}</RouterLink></p>}
            {row.claim_ids.length > 1 && <Muted>The witness count applies to the reading. Each supporting claim has its own evidence.</Muted>}
            {row.claim_ids.map((id, index) => <p key={id}><RouterLink to={`/explore/entity/${id}`}>{row.claim_id === id ? 'Reading claim' : `Supporting claim ${index + 1}`}</RouterLink></p>)}
          </details>
        </li>)}</ol>
        {rows.length > count && <Button variant="ghost" onClick={() => setCount(count + 6)}>More meanings and usage ({rows.length - count})</Button>}
        {facts.length > 0 && (
          <details className={styles.factsDetails}>
            <summary>Direct attested facts ({facts.length})</summary>
            <ul className={styles.facts}>
              {facts.map((f, i) => (
                <li key={`${f.type}:${f.fact}:${i}`}><span className={styles.factType}>{f.type}</span> {f.fact}</li>
              ))}
            </ul>
          </details>
        )}
      </>
    ) : facts.length > 0 ? (
      <>
        <h2>Attested facts</h2>
        <ul className={styles.facts}>
          {facts.map((f, i) => (
            <li key={`${f.type}:${f.fact}:${i}`}><span className={styles.factType}>{f.type}</span> {f.fact}</li>
          ))}
        </ul>
      </>
    ) : (
      <>
        <h2>Meanings and usage</h2>
        <Muted>No recorded description or attested facts were reached for this entity.</Muted>
      </>
    )}
  </div>;
}

function Connections({ field, error, tape }: { field: ResponseField | null; error: string | null; tape: TapeRow[] }) {
  const [limit, setLimit] = useState(6);
  if (error) return null;
  if (!field) return <LoadingText>Reading their relationship…</LoadingText>;
  const connections = field.connections ?? [];
  const shared = field.shared_references ?? [];
  const relations = [...new Set(connections.map(row => row.relation))];
  const sharedTape = tape.filter((t) => t.holder === 'both');
  return <div className={styles.verdict}>
    {connections.length > 0 ? (
      <>
        <Muted>Direct claims between the subjects ({connections.length})</Muted>
        <div className={styles.verdictPills}>{relations.map(relation =>
          <span key={relation} className={styles.verdictText}>{relation}</span>)}</div>
        <ul className={styles.bridgeList}>
          {connections.slice(0, limit).map(row => (
            <li key={row.claim_id} className={styles.bridgeItem}>
              <div className={styles.bridgeLine}>
                {row.from_id ? <RouterLink to={`/explore/entity/${row.from_id}`}>{row.from}</RouterLink> : row.from}
                {` — ${row.relation} — `}
                {row.to_id ? <RouterLink to={`/explore/entity/${row.to_id}`}>{row.to}</RouterLink> : row.to}
              </div>
              <div className={styles.bridgeMeta}>
                <RouterLink to={`/explore/entity/${row.claim_id}`}>
                  Recorded claim{row.witnesses != null && <> · {row.witnesses} {row.witnesses === 1 ? 'witness' : 'witnesses'}</>}
                </RouterLink>
              </div>
            </li>
          ))}
        </ul>
        {connections.length > limit && (
          <Button variant="ghost" onClick={() => setLimit(limit + 8)}>More relationships ({connections.length - limit})</Button>
        )}
      </>
    ) : <Muted>No direct claim between these subjects was found.</Muted>}
    {shared.length > 0 && (
      <details>
        <summary>Claims reaching shared references ({shared.length})</summary>
        <Muted>These claims can share a value or a label without establishing a relationship between the subjects.</Muted>
        <ul className={styles.bridgeList}>
          {shared.slice(0, limit).map(row => (
            <li key={row.claim_id} className={styles.bridgeItem}>
              <div className={styles.bridgeLine}>
                {row.from_id ? <RouterLink to={`/explore/entity/${row.from_id}`}>{row.from}</RouterLink> : row.from}
                {` — ${row.relation} — `}
                {row.to_id ? <RouterLink to={`/explore/entity/${row.to_id}`}>{row.to}</RouterLink> : row.to}
              </div>
              <RouterLink to={`/explore/entity/${row.claim_id}`}>
                Recorded claim{row.witnesses != null && ` · ${row.witnesses} ${row.witnesses === 1 ? 'witness' : 'witnesses'}`}
              </RouterLink>
            </li>
          ))}
        </ul>
        {shared.length > limit && <Button variant="ghost" onClick={() => setLimit(n => n + 8)}>More references ({shared.length - limit})</Button>}
      </details>
    )}
    {sharedTape.length > 0 && (
      <>
        <details>
          <summary>Matching properties ({sharedTape.length})</summary>
          <Muted>Separate claims about each subject have the same predicate and value. This alone establishes no link between them.</Muted>
          <ul className={styles.bridgeList}>
            {sharedTape.map((row, idx) => (
              <li key={`${row.type}:${row.fact}:${idx}`} className={styles.bridgeItem}>
                <span className={styles.factType}>{row.type}</span> {row.fact}
              </li>
            ))}
          </ul>
        </details>
      </>
    )}
  </div>;
}

function ResponseFieldView({ field, error }: { field: ResponseField | null; error: string | null }) {
  const [route, setRoute] = useState<ResponseFieldEntry['route']>('relation');
  const [page, setPage] = useState(0);
  if (error) return <Panel title="Response field"><ErrorText>{error}</ErrorText></Panel>;
  if (!field) return <Panel title="Response field"><LoadingText>Reading relations, containment and shape…</LoadingText></Panel>;
  const rows = field.rows.filter((row) => row.route === route);
  const pages = Math.max(1, Math.ceil(rows.length / 50));
  const current = Math.min(page, pages - 1);
  return (
    <Panel title="Response field">
      <Muted>{field.rows.length.toLocaleString()} responses across {field.rounds} rounds · fan {field.fanout} · {field.nearest} nearest shapes</Muted>
      <div className={styles.responseControls}>
        {(['relation', 'containment', 'shape'] as const).map((value) => (
          <Button key={value} aria-pressed={route === value} onClick={() => { setRoute(value); setPage(0); }}>
            {value === 'relation' ? 'Relations' : value === 'containment' ? 'Containment' : 'Shape'} ({field.rows.filter((row) => row.route === value).length})
          </Button>
        ))}
      </div>
      {route === 'containment' && <Muted>Open a container to inspect its ordered constituents, occurrences and trajectory.</Muted>}
      {route === 'shape' && <Muted>Geometric responses to the pair’s trajectory, ordered here by identity. Distance is shown separately from claim standing.</Muted>}
      <ol className={styles.responseList} start={current * 50 + 1}>
        {rows.slice(current * 50, (current + 1) * 50).map((row, index) => (
          <li key={`${row.round}:${row.occurrence}:${row.entity_id}:${row.claim_id}:${index}`} className={styles.responseRow}>
            <Muted>Round {row.round}</Muted>{' '}
            {row.route === 'shape' ? (
              <><RouterLink to={`/explore/entity/${row.entity_id}`}>{row.label}</RouterLink> · Fréchet {row.distance?.toFixed(5)}</>
            ) : (
              <>
                <RouterLink to={`/explore/entity/${row.anchor_id}`}>{row.anchor ?? row.anchor_id}</RouterLink>{' '}
                {row.route === 'containment' ? 'is contained in' : row.outbound ? '→' : '←'}{' '}
                {row.relation && <><span className={styles.factType}>{row.relation}</span>{' '}{row.outbound ? '→' : '←'}{' '}</>}
                <RouterLink to={`/explore/entity/${row.entity_id}`}>{row.label}</RouterLink>
              </>
            )}
            {row.claim_id && (
              <details>
                <summary>Claim standing{row.witnesses != null && <> · {row.witnesses} {row.witnesses === 1 ? 'source' : 'sources'}</>}{row.usage != null && <> · {row.usage} {row.usage === 1 ? 'observation' : 'observations'}</>}</summary>
                <RouterLink to={`/explore/entity/${row.claim_id}`}>Recorded claim</RouterLink>{' '}
                · rating {row.rating?.toFixed(2)} · deviation {row.deviation?.toFixed(2)} · volatility {row.volatility?.toFixed(6)}
              </details>
            )}
          </li>
        ))}
      </ol>
      {rows.length === 0 && <Muted>No responses in this plane within the selected bounds.</Muted>}
      <div className={styles.responseControls}>
        <Button disabled={current === 0} onClick={() => setPage(current - 1)}>Previous</Button>
        <Muted>Page {current + 1} of {pages}</Muted>
        <Button disabled={current + 1 >= pages} onClick={() => setPage(current + 1)}>Next</Button>
      </div>
    </Panel>
  );
}

function Tape({ tape, xLabel, yLabel }: { tape: TapeRow[]; xLabel: string; yLabel: string }) {
  const both = tape.filter((t) => t.holder === 'both');
  const xOnly = tape.filter((t) => t.holder === 'x-only');
  const yOnly = tape.filter((t) => t.holder === 'y-only');
  return (
    <Panel title="Properties in the returned claims">
      <Muted>Shared values occur in separate claims. A value shown on one side may also occur outside this selection.</Muted>
      <div className={styles.tapeGrid}>
        <TapeCol title={xLabel} rows={xOnly} />
        <TapeCol title="shared" rows={both} accent />
        <TapeCol title={yLabel} rows={yOnly} />
      </div>
    </Panel>
  );
}

function TapeCol({ title, rows, accent }: { title: string; rows: TapeRow[]; accent?: boolean }) {
  return (
    <div className={styles.tapeCol}>
      <div className={`${styles.tapeHead} ${accent ? styles.tapeShared : ''}`}>{title} <span className={styles.tapeCount}>{rows.length}</span></div>
      <ul className={styles.tapeRows}>
        {rows.length === 0 ? <li className={styles.tapeEmpty}>—</li> :
          rows.map((r, i) => (
            <li key={i}><span className={styles.tapeType}>{r.type}</span> {r.fact}</li>
          ))}
      </ul>
    </div>
  );
}
