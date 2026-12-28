import { useEffect, useMemo, useState, useRef } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Field, Input, LoadingText, Muted, Panel } from '@ui';
import { PaymentRequiredError } from '../../../api/client';
import { exploreConsensusGraph, type ExploreGraphWalkFilter } from '../../api';
import { GatePrompt } from '../../components/GatePrompt';
import { ConsensusGraph, type WebGraph } from '../../graph/ConsensusGraph';
import { graphReading, inReading, readings, type Reading } from '../../graph/reading';
import { changeWorld } from '../../../world/context';
import { useAppStore } from '../../../store';
import { useEntityLabels } from '../../../shell/inspector';
import { useExploreStore } from '../../store';
import type { BillingReceipt, ExploreConsensusRow, GraphEdgeFamily } from '../../types';
import { captureRows, type RowSnapshot } from '../../../ui/lib/resultRows';
import { ResultWorkspace } from '../../../ui/composites/ResultWorkspace/ResultWorkspace';
import styles from './GraphTab.module.css';

type Edge = Awaited<ReturnType<typeof exploreConsensusGraph>>['graph']['edges'][number];
const HOPS_MAX = 8;
const FANOUT_MAX = 256;
const NODES_MAX = 2048;
const ALL_FAMILIES: GraphEdgeFamily[] = ['consensus', 'attestation', 'path'];

function clamp(n: number, lo: number, hi: number) {
  return Math.min(hi, Math.max(lo, Math.trunc(n)));
}

function bound(value: string | null, initial: number, lo: number, hi: number) {
  const n = Number(value);
  return value && Number.isInteger(n) && n >= lo && n <= hi ? n : initial;
}

function parseOptionalNonNegInt(raw: string | null): number | undefined {
  if (!raw || !raw.trim()) return undefined;
  const n = Number(raw.trim());
  return Number.isInteger(n) && n >= 0 ? n : undefined;
}

function parseFamiliesParam(raw: string | null, reading: Reading): GraphEdgeFamily[] {
  if (raw) {
    const parsed = raw.split(',').map((s) => s.trim().toLowerCase()).filter(
      (s): s is GraphEdgeFamily => s === 'consensus' || s === 'attestation' || s === 'path',
    );
    if (parsed.length > 0) return Array.from(new Set(parsed));
  }
  if (reading !== 'all') return ['consensus'];
  return [...ALL_FAMILIES];
}

export function GraphTab({
  centerId,
  centerLabel,
  edgesOut,
  edgesIn,
  walkPath,
  onNodeClick,
}: {
  centerId: string;
  centerLabel: string;
  edgesOut: ExploreConsensusRow[];
  edgesIn: ExploreConsensusRow[];
  walkPath: { idHex: string; label: string }[];
  onNodeClick: (id: string) => void;
}) {
  const { tenant, quoteId } = useAppStore();
  const [params, setParams] = useSearchParams();
  const reading = graphReading(params.get('reading'));
  const request = useRef<AbortController | null>(null);
  const [edges, setEdges] = useState<RowSnapshot<Edge> | null>(null);
  const [hops, setHops] = useState(() => bound(params.get('hops'), 4, 1, HOPS_MAX));
  const [fanout, setFanout] = useState(() => bound(params.get('fanout'), 24, 2, FANOUT_MAX));
  const [nodeCapacity, setNodeCapacity] = useState(() => bound(params.get('max_nodes'), 256, 32, NODES_MAX));
  const [families, setFamilies] = useState<GraphEdgeFamily[]>(() => parseFamiliesParam(params.get('families'), reading));
  const [minTier, setMinTier] = useState<string>(() => params.get('min_tier') ?? '');
  const [maxTier, setMaxTier] = useState<string>(() => params.get('max_tier') ?? '');
  const [minWitnesses, setMinWitnesses] = useState<string>(() => params.get('min_witnesses') ?? '');

  const buildFilter = (overrideFamilies?: GraphEdgeFamily[]): ExploreGraphWalkFilter => {
    const activeFamilies = overrideFamilies ?? families;
    return {
      families: activeFamilies.length > 0 && activeFamilies.length < ALL_FAMILIES.length ? activeFamilies : undefined,
      min_tier: parseOptionalNonNegInt(minTier),
      max_tier: parseOptionalNonNegInt(maxTier),
      min_witnesses: parseOptionalNonNegInt(minWitnesses),
    };
  };

  const graphParams = (value: string, overrideFamilies?: GraphEdgeFamily[]) => {
    const activeFamilies = overrideFamilies ?? families;
    return {
      reading: value === 'all' ? null : value,
      hops: String(edges?.context?.hops ?? hops),
      fanout: String(edges?.context?.fanout ?? fanout),
      max_nodes: String(edges?.context?.max_nodes ?? nodeCapacity),
      families: activeFamilies.length > 0 && activeFamilies.length < ALL_FAMILIES.length ? activeFamilies.join(',') : null,
      min_tier: minTier.trim() ? minTier.trim() : null,
      max_tier: maxTier.trim() ? maxTier.trim() : null,
      min_witnesses: minWitnesses.trim() && Number(minWitnesses) > 0 ? minWitnesses.trim() : null,
    };
  };
  const graphLink = (id: string) => `/explore/entity/${id}?${changeWorld(new URLSearchParams(),
    { lens: 'graph', ...graphParams(reading) })}`;
  const [dim, setDim] = useState<'belief' | '2d' | '3d'>('2d');
  const [web, setWeb] = useState<WebGraph | null>(null);
  const [busy, setBusy] = useState(false);
  const [stopped, setStopped] = useState(false);
  const [lastWalk, setLastWalk] = useState<{
    hops:number; fanout:number; nodeCapacity:number; filter:ExploreGraphWalkFilter;
  } | null>(null);
  const [needsGate, setNeedsGate] = useState(false);
  const [receipt, setReceipt] = useState<BillingReceipt | null>(null);
  const [err, setErr] = useState<string | null>(null);

  const starEdges = useMemo(
    () => [...edgesOut, ...edgesIn],
    [edgesOut, edgesIn],
  );
  const names = useMemo(() => new Map(web?.nodes.map(n => [n.id, n.label])), [web]);
  const visible = useMemo(() => {
    if (!edges || reading === 'all') return edges;
    const rows = edges.rows.filter(e => inReading(e, reading));
    return { ...edges, id: `${edges.id}-${reading}`, rows, context: { ...edges.context, reading },
      boundary: `${readings[reading]} · ${rows.length} of ${edges.rows.length} returned links shown · ${edges.boundary}` };
  }, [edges, reading]);
  const view = useMemo(() => {
    if (!web || reading === 'all') return web;
    const links = web.edges.filter(edge => inReading(edge, reading));
    const keep = new Set([centerId]);
    for (const link of links) { keep.add(link.source); keep.add(link.target); }
    return { nodes: web.nodes.filter(node => keep.has(node.id)), edges: links };
  }, [web, reading, centerId]);
  const direct = useMemo(() => visible?.rows.filter(e =>
    e.source_id_hex === centerId || e.target_id_hex === centerId) ?? [], [centerId, visible]);

  async function expand(overrideFamilies?: GraphEdgeFamily[], retry = false) {
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setStopped(false);
    setNeedsGate(false);
    setErr(null);
    const scope = retry && lastWalk ? lastWalk : {hops,fanout,nodeCapacity,filter:buildFilter(overrideFamilies)};
    setLastWalk(scope);
    const {filter} = scope;
    try {
      const res = await exploreConsensusGraph(
        centerId, scope.hops, scope.fanout, scope.nodeCapacity,
        { tenant, quoteId: useExploreStore.getState().quoteId || quoteId, signal: controller.signal },
        filter,
      );
      if (controller.signal.aborted) return;
      const graph = res.graph;
      if (graph.id_hex.toLowerCase() !== centerId.toLowerCase()) throw new Error('Graph subject does not match this selection.');
      useEntityLabels.getState().remember(centerId, graph.label);
      const filterParts: string[] = [];
      if (graph.families && graph.families.length > 0) filterParts.push(`families: ${graph.families.join('+')}`);
      if (graph.min_tier != null || graph.max_tier != null)
        filterParts.push(`tiers ${graph.min_tier ?? 0}–${graph.max_tier ?? '∞'}`);
      if (graph.min_witnesses != null && graph.min_witnesses > 0)
        filterParts.push(`≥${graph.min_witnesses} witnesses`);
      const boundary = [
        `${graph.nodes.length} subjects · ${graph.edges.length} links`,
        `${graph.edges.filter(e => e.kind === 'path').length} placements · ${graph.edges.filter(e => e.kind === 'attestation').length} attestations · ${graph.edges.filter(e => e.kind === 'consensus').length} consensus relations`,
        `Hop limit ${graph.hops} · fanout ${graph.fanout} · capacity ${graph.max_nodes ?? 'unreported'}`,
        ...(filterParts.length > 0 ? [`Pre-fanout: ${filterParts.join(', ')}`] : []),
        graph.truncated ? 'Partial graph returned' : graph.truncated === false ? 'Within reported limits' : 'Truncation unknown',
      ].join(' · ');
      setEdges(captureRows(graph.edges, boundary, {
        center_id: centerId, hops: graph.hops, fanout: graph.fanout, max_nodes: graph.max_nodes, truncated: graph.truncated,
      }));
      setWeb({
        nodes: res.graph.nodes.map((n) => ({
          id: n.id_hex,
          label: n.label,
          hop: n.hop,
          tier: n.tier ?? null,
          beliefX: n.belief_x == null ? undefined : Number(n.belief_x),
          beliefY: n.belief_y == null ? undefined : Number(n.belief_y),
          beliefZ: n.belief_z == null ? undefined : Number(n.belief_z),
        })),
        edges: res.graph.edges.map((e) => ({
          source: e.source_id_hex,
          target: e.target_id_hex,
          kind: e.kind,
          ordinal: e.ordinal,
          run: e.run_length,
          matches: e.matches,
          type: e.type,
          mu: e.eff_mu,
          witnesses: e.witnesses,
          hop: e.hop,
          weight: Number(e.complete_weight ?? 0),
          refuted: Boolean(e.refuted),
          rating: Number(e.rating ?? 0),
          rd: Number(e.rd ?? 0),
          volatility: Number(e.volatility ?? 0),
        })),
      });
      setReceipt(res.billing ?? null);
      setNeedsGate(false);
    } catch (e) {
      if (controller.signal.aborted) return;
      if (e instanceof PaymentRequiredError) {
        setNeedsGate(true);
        return;
      }
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      if (!controller.signal.aborted) setBusy(false);
    }
  }

  function toggleFamily(fam: GraphEdgeFamily) {
    setFamilies((prev) => {
      const has = prev.includes(fam);
      if (has && prev.length === 1) return prev; // Keep at least one family active
      return has ? prev.filter((f) => f !== fam) : [...prev, fam];
    });
  }

  useEffect(() => {
    setWeb(null);
    setEdges(null);
    setNeedsGate(false);
    setReceipt(null);
    let cancelled = false;
    queueMicrotask(() => { if (!cancelled) void expand(); });
    return () => { cancelled = true; request.current?.abort(); };
  }, [centerId, tenant]);

  const familySummary = families.length === ALL_FAMILIES.length ? 'all planes' : families.join('+');

  return (
    <Panel title="Web" fill expandable>
      {needsGate ? (
        <GatePrompt
          serviceId="visualization.deep_export"
          label="Explore paths, witnesses and consensus."
          units={Math.max(1, Math.min(nodeCapacity, hops * fanout))}
          receipt={receipt}
          onReady={() => void expand(undefined, true)}
        />
      ) : null}
      <div className={styles.graphBody}>
        {direct.length > 0 && <nav className={styles.neighbors} aria-label="Recenter graph">
          {direct.map((edge, index) => {
            const incoming = edge.target_id_hex === centerId;
            const other = incoming ? edge.source_id_hex : edge.target_id_hex;
            const role = edge.kind === 'path' ? (incoming ? 'Parent' : edge.type) : edge.type;
            return <Link key={index} to={graphLink(other)}
              title={other} data-handle={other} data-kind={edge.kind} data-position={edge.ordinal}>
              <span>{incoming ? '←' : '→'} {role}{edge.ordinal ? ` · ${edge.ordinal}` : ''}</span>
              {names.get(other) || other}{edge.run_length && edge.run_length > 1 ? ` ×${edge.run_length}` : ''}
            </Link>;
          })}
        </nav>}
        <ConsensusGraph
          key={`${reading}:${families.join(',')}`}
          centerId={centerId}
          centerLabel={centerLabel}
          edges={reading === 'all' ? starEdges : []}
          web={view}
          walkPath={reading === 'all' ? walkPath : []}
          onNodeClick={onNodeClick}
          fill
          dim={dim}
          onDimChange={setDim}
          toolbar={
            <div className={styles.actions}>
              <div className={styles.walkStatus} role="status" aria-live="polite">
                {busy ? <LoadingText>Walking the web…</LoadingText>
                  : stopped ? 'Walk stopped. Coverage is unknown.'
                  : err ? <ErrorText>Walk failed. {err}</ErrorText>
                  : needsGate ? 'Waiting for authorization.'
                  : visible ? visible.boundary
                  : starEdges.length ? `${starEdges.length} direct links from entity detail` : 'Subject only. No traversal displayed.'}
                {(busy || stopped || err || needsGate) && lastWalk && <>
                  <span>Requested {lastWalk.hops} hops · fanout {lastWalk.fanout} · {lastWalk.nodeCapacity} nodes · {lastWalk.filter.families?.join(', ') ?? 'all planes'}</span>
                  {visible && <strong>Previous walk · {visible.boundary}</strong>}
                </>}
              </div>
              {busy && <Button size="sm" onClick={() => {
                request.current?.abort();
                setStopped(true);
                setBusy(false);
              }}>Stop walk</Button>}
              {(err || stopped) && <>
                <Button size="sm" onClick={() => void expand(undefined,true)}>Retry same walk</Button>
                <details><summary>Walk diagnostic</summary>
                  <pre tabIndex={0}>{JSON.stringify({subject:centerId, ...lastWalk, error:err ?? 'stopped'}, null, 2)}</pre>
                </details>
              </>}
              <select className={styles.reading} aria-label="Filter returned graph links" value={reading}
                onChange={e => {
                  const nextReading = graphReading(e.target.value);
                  const nextFamilies: GraphEdgeFamily[] = nextReading === 'all' ? [...ALL_FAMILIES] : ['consensus'];
                  setFamilies(nextFamilies);
                  setParams(changeWorld(params, graphParams(nextReading, nextFamilies)),
                    { preventScrollReset: true });
                  void expand(nextFamilies);
                }}>
                {Object.entries(readings).map(([value, name]) => <option key={value} value={value}>{name}</option>)}
              </select>
              <details className={styles.settings}>
                <summary className={styles.settingsSummary}>
                  Graph settings · {hops} {hops === 1 ? 'hop' : 'hops'} · {fanout}/node · {nodeCapacity} cap · {familySummary}
                </summary>
                <div className={styles.settingsBody}>
                  <div className={styles.familyRow} role="group" aria-label="Server pre-fanout edge families">
                    <span>Walk planes (server pre-fanout):</span>
                    <label>
                      <input type="checkbox" checked={families.includes('consensus')} onChange={() => toggleFamily('consensus')} />
                      Consensus claims
                    </label>
                    <label>
                      <input type="checkbox" checked={families.includes('attestation')} onChange={() => toggleFamily('attestation')} />
                      Witness attestations
                    </label>
                    <label>
                      <input type="checkbox" checked={families.includes('path')} onChange={() => toggleFamily('path')} />
                      Paths &amp; constituents
                    </label>
                  </div>
                  <Field label="hops" layout="row" htmlFor="web-hops">
                    <Input
                      id="web-hops"
                      type="number"
                      min={1}
                      max={HOPS_MAX}
                      value={hops}
                      onChange={(e) => setHops(clamp(Number(e.target.value) || 1, 1, HOPS_MAX))}
                      aria-label="Hop depth"
                    />
                  </Field>
                  <Field label="fanout" layout="row" htmlFor="web-fanout">
                    <Input
                      id="web-fanout"
                      type="number"
                      min={2}
                      max={FANOUT_MAX}
                      value={fanout}
                      onChange={(e) => setFanout(clamp(Number(e.target.value) || 8, 2, FANOUT_MAX))}
                      aria-label="Fanout per parent"
                    />
                  </Field>
                  <Field label="capacity" layout="row" htmlFor="web-max-nodes">
                    <Input
                      id="web-max-nodes"
                      type="number"
                      min={32}
                      max={NODES_MAX}
                      step={32}
                      value={nodeCapacity}
                      onChange={(e) => setNodeCapacity(clamp(Number(e.target.value) || 32, 32, NODES_MAX))}
                      aria-label="Maximum graph nodes"
                    />
                  </Field>
                  <Field label="min tier" layout="row" htmlFor="web-min-tier">
                    <Input
                      id="web-min-tier"
                      type="number"
                      min={0}
                      max={16}
                      placeholder="any"
                      value={minTier}
                      onChange={(e) => setMinTier(e.target.value)}
                      aria-label="Minimum traversal tier"
                    />
                  </Field>
                  <Field label="max tier" layout="row" htmlFor="web-max-tier">
                    <Input
                      id="web-max-tier"
                      type="number"
                      min={0}
                      max={16}
                      placeholder="any"
                      value={maxTier}
                      onChange={(e) => setMaxTier(e.target.value)}
                      aria-label="Maximum traversal tier"
                    />
                  </Field>
                  <Field label="min witnesses" layout="row" htmlFor="web-min-witnesses">
                    <Input
                      id="web-min-witnesses"
                      type="number"
                      min={0}
                      placeholder="0"
                      value={minWitnesses}
                      onChange={(e) => setMinWitnesses(e.target.value)}
                      aria-label="Minimum witnesses for claim expansion"
                    />
                  </Field>
                </div>
              </details>
              <Button type="button" size="sm" onClick={() => {
                setParams(changeWorld(params, graphParams(reading)),
                  { replace: true, preventScrollReset: true });
                void expand();
              }} disabled={busy}>
                {busy ? 'Walking…' : web ? 'Walk again' : 'Walk the web'}
              </Button>
              {web && reading === 'all' && starEdges.length > 0 ? (
                <Button type="button" size="sm" variant="ghost" onClick={() => { setWeb(null); setEdges(null); }} disabled={busy}>
                  Back to direct strands
                </Button>
              ) : null}
            </div>
          }
        />
        {web && visible ? <>
          {reading !== 'all' && visible.rows.length === 0 &&
            <Muted>No matching relations in this walk. Show all links or widen the walk in Graph settings.</Muted>}
          <details>
            <summary>Inspect and export returned links</summary>
            <ResultWorkspace compact scopeKey={visible.id} label="Graph links" snapshot={visible}
              columns={[
                {key:'source_id_hex',label:'From',render:row => <Button variant="ghost" title={row.source_id_hex} aria-label={[names.get(row.source_id_hex), row.source_id_hex].filter(Boolean).join(' · ')} onClick={() => onNodeClick(row.source_id_hex)}>{names.get(row.source_id_hex) || row.source_id_hex}</Button>},
                {key:'kind',label:'Link'},
                {key:'type',label:'Relation'},
                {key:'target_id_hex',label:'To',render:row => <Button variant="ghost" title={row.target_id_hex} aria-label={[names.get(row.target_id_hex), row.target_id_hex].filter(Boolean).join(' · ')} onClick={() => onNodeClick(row.target_id_hex)}>{names.get(row.target_id_hex) || row.target_id_hex}</Button>},
                {key:'hop',label:'Hop'}, {key:'ordinal',label:'Position'}, {key:'run_length',label:'Run'},
                {key:'witnesses',label:'Witnesses',render:row => row.kind === 'path' ? '—' : row.witnesses},
                {key:'matches',label:'Matches'},
                {key:'claim_id_hex',label:'Claim',render:row => row.claim_id_hex ? <Link to={graphLink(row.claim_id_hex)}>{row.claim_id_hex}</Link> : '—'},
              ]} />
          </details>
        </> : null}
      </div>
    </Panel>
  );
}
