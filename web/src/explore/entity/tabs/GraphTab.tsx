import { useEffect, useMemo, useState, useRef } from 'react';
import { Button, ErrorText, Field, Input, LoadingText, Muted, Panel } from '@ui';
import { PaymentRequiredError } from '../../../api/client';
import { exploreConsensusGraph } from '../../api';
import { GatePrompt } from '../../components/GatePrompt';
import { ConsensusGraph, type WebGraph } from '../../graph/ConsensusGraph';
import { useAppStore } from '../../../store';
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
  const request = useRef<AbortController | null>(null);
  const [edges, setEdges] = useState<RowSnapshot<Edge> | null>(null);
  const [hops, setHops] = useState(4);
  const [fanout, setFanout] = useState(24);
  const [nodeCapacity, setNodeCapacity] = useState(256);
  const [dim, setDim] = useState<'belief' | '2d' | '3d'>('belief');
  const [web, setWeb] = useState<WebGraph | null>(null);
  const [busy, setBusy] = useState(false);
  const [needsGate, setNeedsGate] = useState(false);
  const [receipt, setReceipt] = useState<BillingReceipt | null>(null);
  const [err, setErr] = useState<string | null>(null);


  const starEdges = useMemo(
    () => [...edgesOut, ...edgesIn],
    [edgesOut, edgesIn],
  );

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
      const boundary = [
        `${graph.nodes.length} subjects · ${graph.edges.length} links`,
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
          label="Expand the multi-hop consensus web."
          units={Math.max(1, Math.min(nodeCapacity, hops * fanout))}
          receipt={receipt}
          onReady={() => void expand()}
        />
      ) : null}
      <div className={styles.graphBody}>
        <ConsensusGraph
          centerId={centerId}
          centerLabel={centerLabel}
          edges={starEdges}
          web={web}
          walkPath={walkPath}
          onNodeClick={onNodeClick}
          fill
          dim={dim}
          onDimChange={setDim}
          toolbar={
            <div className={styles.actions}>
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
              <Button type="button" size="sm" onClick={() => void expand()} disabled={busy}>
                {busy ? 'Walking…' : web ? 'Walk again' : 'Walk the web'}
              </Button>
              {web ? (
                <Button type="button" size="sm" variant="ghost" onClick={() => { setWeb(null); setEdges(null); }} disabled={busy}>
                  Back to direct strands
                </Button>
              ) : null}
            </div>
          }
        />
        {web && edges ? <>
          <Muted className={styles.note}>{edges.boundary}</Muted>
          <details>
            <summary>Inspect and export returned links</summary>
            <ResultWorkspace compact scopeKey={edges.id} label="Graph links" snapshot={edges}
              columns={[
                {key:'source_id_hex',label:'From',render:row => <Button variant="ghost" onClick={() => onNodeClick(row.source_id_hex)}>{row.source_id_hex}</Button>},
                {key:'type',label:'Relation'},
                {key:'target_id_hex',label:'To',render:row => <Button variant="ghost" onClick={() => onNodeClick(row.target_id_hex)}>{row.target_id_hex}</Button>},
                {key:'hop',label:'Hop'}, {key:'witnesses',label:'Witnesses'},
              ]} />
          </details>
        </> : <Muted className={styles.note}>{starEdges.length} direct links returned</Muted>}
        {busy && !web ? <LoadingText>Walking the web…</LoadingText> : null}
        {err ? <ErrorText>{err}</ErrorText> : null}
      </div>
    </Panel>
  );
}
