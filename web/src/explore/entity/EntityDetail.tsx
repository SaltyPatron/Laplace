import { Suspense, useEffect, useMemo, useState } from 'react';
import { useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { exploreLexicon } from '../../query/api';
import type { ResponseField } from '../../query/types';
import {
  Button,
  ErrorText,
  LoadingText,
  Muted,
  NavTabs,
  Panel,
  cn,
} from '@ui';
import { PaymentRequiredError } from '../../api/client';
import {
  exploreDecompose,
  exploreEntity,
  exploreExport,
  type ExploreExportRequestBody,
  exploreNeighbors,
  explorePreview,
} from '../api';
import { GatePrompt } from '../components/GatePrompt';
import { RelationChip } from '../components/RelationChip';
import { entityDestination } from '../components/entityDestination';
import { changeWorld } from '../../world/context';
import { WorldLink as RouterLink, WorldProjection } from '../../world/WorldLink';
import { presentations } from '../../world/presentations';
import { type GlomeNode } from '../glome/GlomeCanvas';
import { useAppStore } from '../../store';
import { useEntityLabels } from '../../shell/inspector';
import { useExploreStore } from '../store';
import type { BillingReceipt, ExploreEntityPreviewResponse, ExploreEntityResponse } from '../types';
import styles from './EntityDetail.module.css';
import { EntityHeader } from './EntityHeader';
import { LexiconEntry } from './LexiconEntry';
import { decomposableSurface, decompositionMatchesEntity } from './decomposeSurface';
import type { EntityTab, NeighborMode } from './tabs/types';
import { EntityTabPanel, TAB_IDS, TAB_PREFETCH } from './EntityTabPanel';

type EntityProps = { selectedId?: string; selectedLabel?: string; selectedType?: string };

export function EntityDetail(props: EntityProps = {}) {
  const { idHex: routeId = '' } = useParams();
  const idHex = props.selectedId ?? routeId;
  const scope = useAppStore(s => JSON.stringify([s.tenant, s.authorityRevision, idHex]));
  return <EntityInspection key={scope} {...props} idHex={idHex} />;
}

function EntityInspection({ idHex, selectedLabel, selectedType }: EntityProps & { idHex: string }) {
  const nav = useNavigate();
  const location = useLocation();
  const [params, setParams] = useSearchParams();
  const { tenant, quoteId, setExploreSeedPrompt } = useAppStore();
  const exploreQuote = useExploreStore((s) => s.quoteId);
  const walkPath = useExploreStore((s) => s.walkPath);
  const setBreadcrumb = useExploreStore((s) => s.setBreadcrumb);
  const tab: EntityTab = TAB_IDS.includes(params.get('detail') as EntityTab) ? params.get('detail') as EntityTab : 'overview';
  const setTab = (value: EntityTab) => setParams(changeWorld(params, { detail: value === 'overview' ? null : value, inspect: '1' }), { preventScrollReset: true });
  const [preview, setPreview] = useState<ExploreEntityPreviewResponse | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  // A label already seen anywhere (search result, chip, palette) titles the page before its own read returns.
  const knownLabel = useEntityLabels((s) => s.labels[idHex.toLowerCase()]);
  const rememberLabel = useEntityLabels((s) => s.remember);
  const [entity, setEntity] = useState<ExploreEntityResponse | null>(null);
  const [unlocked, setUnlocked] = useState(false);
  const [inspectReceipt, setInspectReceipt] = useState<BillingReceipt | null>(null);
  const [exportReceipt, setExportReceipt] = useState<BillingReceipt | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [exportBusy, setExportBusy] = useState(false);
  const [expand, setExpand] = useState(false);
  const [exportSummary, setExportSummary] = useState<string | null>(null);
  const [neighborsUnlocked, setNeighborsUnlocked] = useState(false);
  const [neighborMode, setNeighborMode] = useState<NeighborMode>('structural');
  const [neighbors, setNeighbors] = useState<Awaited<ReturnType<typeof exploreNeighbors>>['neighbors'] | null>(null);
  const [decomposeNodes, setDecomposeNodes] = useState<Awaited<ReturnType<typeof exploreDecompose>>['nodes'] | null>(null);
  const [decomposeBusy, setDecomposeBusy] = useState(false);
  const [copied, setCopied] = useState(false);
  const [detailLoading, setDetailLoading] = useState(false);
  const [needsGate, setNeedsGate] = useState(false);
  const [lexicon, setLexicon] = useState<ResponseField | null>(null);
  const [lexiconError, setLexiconError] = useState<string | null>(null);
  const [lexiconGated, setLexiconGated] = useState(false);
  const [lexiconAttempt, setLexiconAttempt] = useState(0);
  const inspectOpen = params.get('inspect') === '1' || params.has('detail');

  const quote = exploreQuote || quoteId;
  const walkHighlight = walkPath.map((n) => n.idHex);
  const declaredType = selectedType ?? preview?.type ?? entity?.type;
  const requestedPresentation = params.get('presentation');
  const presentation = presentations.find(item => item.id === requestedPresentation)
    ?? presentations.find(item => declaredType && item.types.includes(declaredType)) ?? presentations[0];
  const availablePresentations = presentations.filter(item => !item.types.length || item.types.includes(declaredType ?? '') || item.id === presentation.id);

  useEffect(() => {
    setLexicon(null); setLexiconError(null); setLexiconGated(false);
    if (presentation.id !== 'knowledge') return;
    const controller = new AbortController();
    exploreLexicon(idHex, undefined, { tenant, quoteId: quote, signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setLexicon(value); })
      .catch(failure => {
        if (controller.signal.aborted) return;
        if (failure instanceof PaymentRequiredError) setLexiconGated(true);
        else setLexiconError(failure instanceof Error ? failure.message : String(failure));
      });
    return () => controller.abort();
  }, [idHex, tenant, quote, lexiconAttempt, presentation.id]);

  useEffect(() => {
    if (preview || (selectedLabel && !inspectOpen)) return;
    const controller = new AbortController();
    explorePreview(idHex, { tenant, signal: controller.signal }).then(p => {
      if (controller.signal.aborted) return;
      setPreview(p);
      if (p.label) rememberLabel(p.id_hex, p.label);
      setBreadcrumb({ entityLabel: p.label, entityId: p.id_hex });
    }).catch(error => {
      if (!controller.signal.aborted) setPreviewError(error instanceof Error ? error.message : String(error));
    });
    return () => controller.abort();
  }, [idHex, selectedLabel, inspectOpen, preview, tenant, setBreadcrumb, rememberLabel]);

  useEffect(() => {
    if (!inspectOpen || unlocked || detailLoading || needsGate || err) return;
    void loadDetail(false);
  }, [inspectOpen, unlocked, detailLoading, needsGate, err, idHex, tenant, quote]);

  async function loadDetail(all: boolean) {
    if (detailLoading) return;
    setDetailLoading(true);
    setErr(null);
    try {
      const quoteId = useExploreStore.getState().quoteId || useAppStore.getState().quoteId;
      const res = await exploreEntity(idHex, { tenant, quoteId },
        all ? { consensus_limit: -1, evidence_limit: -1 } : undefined);
      if (res.entity.id_hex.toLowerCase() !== idHex.toLowerCase())
        throw new Error('The inspection returned a different entity.');
      const scan = res.entity.scan;
      if (all && (!scan || scan.consensus_in_truncated !== false || scan.consensus_out_truncated !== false
        || scan.evidence_truncated !== false))
        throw new Error('The server could not confirm a complete read. Your previous results are still shown.');
      setEntity(res.entity);
      setInspectReceipt(res.billing ?? null);
      setNeedsGate(false);
      setUnlocked(true);
    } catch (e) {
      if (!all && e instanceof PaymentRequiredError) setNeedsGate(true);
      else setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setDetailLoading(false);
      setExpand(false);
    }
  }

  async function loadNeighbors() {
    setErr(null);
    try {
      const n = await exploreNeighbors(idHex, 12, { tenant, quoteId: quote });
      setNeighbors(n.neighbors);
      setNeighborsUnlocked(true);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    }
  }

  async function runDecompose() {
    if (!entity) return;
    // Decompose the entity's own text surface, never its display label: a label
    // can be a lexicalization, a record's parts or a typed short id.
    const surface = decomposableSurface(entity, preview);
    if (surface === null) return;
    setDecomposeBusy(true);
    setErr(null);
    try {
      const res = await exploreDecompose(surface);
      if (!decompositionMatchesEntity(entity.id_hex, res.root_id_hex)) {
        setDecomposeNodes(null);
        setErr(`"${surface}" decomposes to ${res.root_id_hex}, not this entity; its structure is shown under Constituents.`);
        return;
      }
      setDecomposeNodes(res.nodes);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setDecomposeBusy(false);
    }
  }

  async function downloadExport(options?: ExploreExportRequestBody) {
    if (exportBusy) return;
    setExportBusy(true);
    setExportSummary(null);
    setErr(null);
    try {
      const res = await exploreExport(
        idHex,
        options ?? { full: true, include_members: true, include_peers: true },
        { tenant, quoteId: quote },
      );
      if (res.export.id_hex.toLowerCase() !== idHex.toLowerCase())
        throw new Error('Export identity mismatch. Download stopped.');
      setExportReceipt(res.billing ?? null);
      const { scan, members, peers } = res.export;
      if (!scan || scan.members_loaded !== members.length || scan.peers_loaded !== peers.length
        || typeof scan.members_truncated !== 'boolean' || typeof scan.peers_truncated !== 'boolean' || !scan.peer_scope)
        throw new Error('The server did not confirm member and peer coverage. Download stopped.');
      if ((options?.full ?? true) && (!scan.full || scan.members_truncated || scan.peers_truncated ||
        scan.peers_limit !== -1 || scan.members_limit !== -1 || scan.consensus_in_truncated !== false ||
        scan.consensus_out_truncated !== false || scan.evidence_truncated !== false))
        throw new Error('The full export was incomplete. Download stopped.');
      setExportSummary(`Export · ${members.length.toLocaleString()} member links (${scan.members_truncated ? 'partial' : 'complete'}) · ` +
        `${peers.length.toLocaleString()} peer links (${scan.peers_truncated ? 'partial' : 'complete'}). ${scan.peer_scope}.` +
        (scan.graph_truncated ? ' Graph traversal was partial.' : ''));
      const blob = new Blob([JSON.stringify(res.export, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `laplace-export-${idHex.slice(0, 8)}.json`;
      a.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setExportBusy(false);
    }
  }

  function copyId() {
    void navigator.clipboard.writeText(idHex);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  }

  function askSubstrate() {
    setExploreSeedPrompt(`Tell me about "${preview?.label ?? selectedLabel ?? idHex}" (entity ${idHex}) in the substrate consensus graph.`);
    nav('/chat', { state: { subject: idHex, revision: useAppStore.getState().authorityRevision } });
  }

  const glomeExtraNodes = useMemo((): GlomeNode[] => {
    if (!neighborsUnlocked || !neighbors) return [];
    if (neighborMode === 'structural') {
      // Real S³ coords from structural_neighbors_of — never decorative Math.sin slots.
      return neighbors.structural
        .filter((n) => n.x != null && n.y != null && n.z != null)
        .map((n) => ({
          id: n.neighbor_id_hex ?? `nn-${n.neighbor}`,
          label: n.neighbor,
          x: n.x!,
          y: n.y!,
          z: n.z!,
          radius: n.radius ?? 0.8,
          kind: 'neighbor' as const,
        }));
    }
    // Semantic facts are consensus strings, not S³ points — do not invent positions.
    return [];
  }, [neighbors, neighborsUnlocked, neighborMode]);

  const show = entity;
  const fillTab = inspectOpen && unlocked && (tab === 'graph' || tab === 'glome');

  return (
    <WorldProjection><div className={cn(styles.detail, fillTab && styles.detailFill)}>
      {preview ? <EntityHeader
        preview={preview}
        copied={copied}
        unlocked={unlocked}
        exportBusy={exportBusy}
        onCopyId={copyId}
        onExport={() => setTab('export')}
        onAskSubstrate={askSubstrate}
      /> : <header className={styles.header}><div><h2 title={idHex}>{selectedLabel ?? knownLabel ?? entity?.label ?? (previewError ? idHex : 'Loading…')}</h2><Button variant="ghost" size="sm" onClick={copyId}>{copied ? 'Reference copied' : 'Copy reference'}</Button></div><div className={styles.actions}><Button asChild variant="ghost" size="sm"><RouterLink to={`/explore/entity/${idHex}`}>Full entity</RouterLink></Button><Button variant="ghost" onClick={askSubstrate}>Ask substrate</Button></div></header>}

      <NavTabs label="Subject presentations" tabs={availablePresentations.map(item => ({ id: item.id, label: item.label, active: item.id === presentation.id,
        href: `${location.pathname}?${changeWorld(params, { presentation: item.id })}`,
        onClick: () => setParams(changeWorld(params, { presentation: item.id === 'knowledge' ? 'knowledge' : item.id }), { preventScrollReset: true }) }))} />
      {preview?.exists === false && <p role="status">This preview did not report the addressed content as present. The reference is retained; calculating an identity alone does not establish recorded knowledge.</p>}
      {requestedPresentation && !presentations.some(item => item.id === requestedPresentation) && <ErrorText>The requested presentation “{requestedPresentation}” is unavailable. Its reference has been retained.</ErrorText>}
      {presentation.render ? <Suspense fallback={<LoadingText>Reading subject presentation…</LoadingText>}>{presentation.render(idHex)}</Suspense>
        : fillTab ? null
        : lexiconGated ? <GatePrompt serviceId="inspect" label="Read recorded meanings, usage and relationships." onReady={() => setLexiconAttempt(value => value + 1)} />
          : <LexiconEntry key={idHex} field={lexicon} error={lexiconError} onRetry={() => setLexiconAttempt(value => value + 1)} />}

      <NavTabs
        label="Entity inspection views"
        tabs={TAB_IDS.map((t) => ({
          id: t,
          label: t[0].toUpperCase() + t.slice(1),
          active: inspectOpen && tab === t,
          href: `${location.pathname}?${changeWorld(params, { detail: t === 'overview' ? null : t, inspect: '1' })}`,
          onIntent: () => { void TAB_PREFETCH[t](); },
          onClick: () => setTab(t),
        }))}
      />

      <details className={styles.inspector} open={inspectOpen} onToggle={event => {
        const open = event.currentTarget.open;
        if (open !== inspectOpen) setParams(changeWorld(params, { inspect: open ? '1' : null, detail: open ? params.get('detail') : null }), { preventScrollReset: true });
      }}>
        <summary>Structure, standing and evidence</summary>
        {previewError && <ErrorText>Entity metadata: {previewError}</ErrorText>}

      {inspectOpen && !unlocked ? (
        <>
          <Panel title="Preview">
            {detailLoading ? <LoadingText>Loading detail…</LoadingText> : null}
            <ul className={styles.previewFacts}>
              {preview?.preview_facts.map((f, i) => (
                <li key={i}>
                  <RelationChip type={f.type} label={f.fact} mu={f.eff_mu} witnesses={f.witnesses} />
                </li>
              ))}
            </ul>
          </Panel>
          {needsGate ? (
            <GatePrompt
              serviceId="inspect"
              label="Inspect relationships, geometry and evidence."
              receipt={inspectReceipt}
              onReady={() => void loadDetail(false)}
            />
          ) : err ? (
            <Button onClick={() => void loadDetail(false)}>Retry entity detail</Button>
          ) : detailLoading ? null : (
            <Muted>Loading entity detail…</Muted>
          )}
        </>
      ) : null}

      {inspectOpen && unlocked && show ? (
        <>
          {(tab === 'overview' || tab === 'provenance') && entity &&
            (!entity.scan || (tab === 'overview'
              ? entity.scan.consensus_in_truncated || entity.scan.consensus_out_truncated
              : entity.scan.evidence_truncated)) && (
            expand ? <GatePrompt serviceId="inspect" label="Read all incoming and outgoing claims and testimony."
              onReady={() => loadDetail(true)} />
              : <Button variant="ghost" onClick={() => setExpand(true)}>Load all claims and testimony</Button>
          )}
          {tab === 'export' && exportSummary && <p role="status">{exportSummary}</p>}
          <div className={fillTab ? styles.tabFill : undefined}>
            <EntityTabPanel
              tab={tab}
              show={show}
              preview={preview}
              walkPath={walkPath}
              onNodeClick={(id) => nav(entityDestination(id, location), { preventScrollReset: true })}
              neighborMode={neighborMode}
              neighborsUnlocked={neighborsUnlocked}
              glomeExtraNodes={glomeExtraNodes}
              walkHighlight={walkHighlight}
              onNeighborModeChange={setNeighborMode}
              onLoadNeighbors={() => void loadNeighbors()}
              decomposeNodes={decomposeNodes}
              decomposeBusy={decomposeBusy}
              onDecompose={() => void runDecompose()}
              exportBusy={exportBusy}
              onExport={(opts) => void downloadExport(opts)}
              exportReceipt={exportReceipt}
            />
          </div>
        </>
      ) : null}

      {err ? <ErrorText>{err}</ErrorText> : null}
      </details>
    </div></WorldProjection>
  );
}
