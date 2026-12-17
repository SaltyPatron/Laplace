import { useEffect, useMemo, useState, useRef } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Field, Input, LoadingText, Muted, Panel } from '@ui';
import { PaymentRequiredError } from '../../../api/client';
import { exploreConsensusGraph } from '../../api';
import { GatePrompt } from '../../components/GatePrompt';
import { ConsensusGraph, type WebGraph } from '../../graph/ConsensusGraph';
import { graphReading, inReading, readings } from '../../graph/reading';
import { changeWorld } from '../../../world/context';
import { useAppStore } from '../../../store';
import { useEntityLabels } from '../../../shell/inspector';
import { useExploreStore } from '../../store';
import type { BillingReceipt, ExploreConsensusRow } from '../../types';
import { captureRows, type RowSnapshot } from '../../../ui/lib/resultRows';
import { ResultWorkspace } from '../../../ui/composites/ResultWorkspace/ResultWorkspace';
import styles from './GraphTab.module.css';

type Edge = Awaited<ReturnType<typeof exploreConsensusGraph>>['graph']['edges'][number];
const HOPS_MAX = 8;
const FANOUT_MAX = 256;
const NODES_MAX = 2048;

function clamp(n: number, lo: number, hi: number) {
  return Math.min(hi, Math.max(lo, Math.trunc(n)));
}

function bound(value: string | null, initial: number, lo: number, hi: number) {
  const n = Number(value);
  return value && Number.isInteger(n) && n >= lo && n <= hi ? n : initial;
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
  const graphParams = (value: string) => ({
    reading: value === 'all' ? null : value,
    hops: String(edges?.context?.hops ?? hops),
    fanout: String(edges?.context?.fanout ?? fanout),
    max_nodes: String(edges?.context?.max_nodes ?? nodeCapacity),
  });
  const graphLink = (id: string) => `/explore/entity/${id}?${changeWorld(new URLSearchParams(),
    { lens: 'graph', ...graphParams(reading) })}`;
  const [dim, setDim] = useState<'belief' | '2d' | '3d'>('2d');
  const [web, setWeb] = useState<WebGraph | null>(null);
  const [busy, setBusy] = useState(false);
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

  async function expand() {
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    setBusy(true);
    setErr(null);
    try {
      const res = await exploreConsensusGraph(
        centerId, hops, fanout, nodeCapacity, { tenant, quoteId: useExploreStore.getState().quoteId || quoteId, signal: controller.signal },
      );
      if (controller.signal.aborted) return;
      const graph = res.graph;
      if (graph.id_hex.toLowerCase() !== centerId.toLowerCase()) throw new Error('Graph subject does not match this selection.');
      useEntityLabels.getState().remember(centerId, graph.label);
      const boundary = [
        `${graph.nodes.length} subjects · ${graph.edges.length} links`,
        `${graph.edges.filter(e => e.kind === 'path').length} placements · ${graph.edges.filter(e => e.kind === 'attestation').length} attestations · ${graph.edges.filter(e => e.kind === 'consensus').length} consensus relations`,
        `Hop limit ${graph.hops} · fanout ${graph.fanout} · capacity ${graph.max_nodes ?? 'unreported'}`,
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

  useEffect(() => {
    setWeb(null);
    setEdges(null);
    setNeedsGate(false);
    setReceipt(null);
    void expand();
    return () => request.current?.abort();
  }, [centerId, tenant]);

  return (
    <Panel title="Web" fill expandable>
      {needsGate ? (
        <GatePrompt
          serviceId="visualization.deep_export"
          label="Explore paths, witnesses and consensus."
          units={Math.max(1, Math.min(nodeCapacity, hops * fanout))}
          receipt={receipt}
          onReady={() => void expand()}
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
          key={reading}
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
              <select className={styles.reading} aria-label="Filter returned graph links" value={reading}
                onChange={e => setParams(changeWorld(params, graphParams(e.target.value)),
                  { preventScrollReset: true })}>
                {Object.entries(readings).map(([value, name]) => <option key={value} value={value}>{name}</option>)}
              </select>
              <details className={styles.settings}>
                <summary className={styles.settingsSummary}>
                  Graph settings · {hops} {hops === 1 ? 'hop' : 'hops'} · {fanout} per subject · up to {nodeCapacity} subjects
                </summary>
                <div className={styles.settingsBody}>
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
                </div>
              </details>
              <Button type="button" size="sm" onClick={() => {
                setParams(changeWorld(params, { hops: String(hops), fanout: String(fanout), max_nodes: String(nodeCapacity) }),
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
          <Muted className={styles.note}>{visible.boundary}</Muted>
          {reading !== 'all' && visible.rows.length === 0 &&
            <Muted>No matching relations in this walk. Show all links or widen the walk in Graph settings.</Muted>}
          <details>
            <summary>Inspect and export returned links</summary>
            <ResultWorkspace compact scopeKey={visible.id} label="Graph links" snapshot={visible}
              columns={[
                {key:'source_id_hex',label:'From',render:row => <Button variant="ghost" title={row.source_id_hex} onClick={() => onNodeClick(row.source_id_hex)}>{names.get(row.source_id_hex) || row.source_id_hex}</Button>},
                {key:'kind',label:'Link'},
                {key:'type',label:'Relation'},
                {key:'target_id_hex',label:'To',render:row => <Button variant="ghost" title={row.target_id_hex} onClick={() => onNodeClick(row.target_id_hex)}>{names.get(row.target_id_hex) || row.target_id_hex}</Button>},
                {key:'hop',label:'Hop'}, {key:'ordinal',label:'Position'}, {key:'run_length',label:'Run'},
                {key:'witnesses',label:'Witnesses',render:row => row.kind === 'path' ? '—' : row.witnesses},
                {key:'matches',label:'Matches'},
                {key:'claim_id_hex',label:'Claim',render:row => row.claim_id_hex ? <Link to={graphLink(row.claim_id_hex)}>{row.claim_id_hex}</Link> : '—'},
              ]} />
          </details>
        </> : reading === 'all' && <Muted className={styles.note}>{starEdges.length} direct links returned</Muted>}
        {busy && !web ? <LoadingText>Walking the web…</LoadingText> : null}
        {err ? <ErrorText>{err}</ErrorText> : null}
      </div>
    </Panel>
  );
}
