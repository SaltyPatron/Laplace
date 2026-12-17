/** Consensus-graph controls and key: projection/hops/fanout/capacity toolbar, client filters, relation toggles and "How to read this". */
import type { ReactNode } from 'react';
import { Button, Field, Input, Muted, SegmentedControl, ToggleButton } from '@ui';
import styles from './ConsensusGraph.module.css';
import { relationWords } from '../../domain/Strand/StrandList';
import { clamp, tierBucketLabel, type Dim, type OrphanMode } from './graphData';

export function GraphLegend({
  dim,
  onDimChange,
  hops,
  hopsMax,
  onHopsChange,
  fanout,
  fanoutMax,
  onFanoutChange,
  maxNodes,
  maxNodesMax,
  onMaxNodesChange,
  toolbar,
  nodeCount,
  totalNodeCount,
  linkCount,
  totalLinkCount,
  orphanCount = 0,
  maxHop,
  maxAvailableHop = 0,
  hopCeiling,
  onHopCeilingChange,
  availableTiers = [],
  hiddenTiers,
  onToggleTier,
  hasNullBelief = false,
  requireBelief = false,
  onToggleRequireBelief,
  orphanMode = 'hide',
  onToggleOrphanMode,
  searchQuery = '',
  searchMatchCount = 0,
  onSearchQueryChange,
  egoLabel,
  onClearEgo,
  expanded,
  relations,
  hidden,
  onToggleRelation,
  onShowAllRelations,
  beliefMode,
  walkSteps,
  isFullscreen = false,
  onToggleFullscreen,
}: {
  dim: Dim;
  onDimChange?: (d: Dim) => void;
  hops?: number;
  hopsMax: number;
  onHopsChange?: (n: number) => void;
  fanout?: number;
  fanoutMax: number;
  onFanoutChange?: (n: number) => void;
  maxNodes?: number;
  maxNodesMax: number;
  onMaxNodesChange?: (n: number) => void;
  toolbar?: ReactNode;
  nodeCount: number;
  totalNodeCount?: number;
  linkCount: number;
  totalLinkCount?: number;
  orphanCount?: number;
  maxHop: number;
  maxAvailableHop?: number;
  hopCeiling?: number | null;
  onHopCeilingChange?: (h: number | null) => void;
  availableTiers?: [string, number][];
  hiddenTiers?: ReadonlySet<string>;
  onToggleTier?: (bucket: string) => void;
  hasNullBelief?: boolean;
  requireBelief?: boolean;
  onToggleRequireBelief?: () => void;
  orphanMode?: OrphanMode;
  onToggleOrphanMode?: () => void;
  searchQuery?: string;
  searchMatchCount?: number;
  onSearchQueryChange?: (q: string) => void;
  egoLabel?: string | null;
  onClearEgo?: () => void;
  expanded: boolean;
  relations: [string, number][];
  hidden: ReadonlySet<string>;
  onToggleRelation: (type: string) => void;
  onShowAllRelations?: () => void;
  beliefMode: boolean;
  walkSteps: number;
  isFullscreen?: boolean;
  onToggleFullscreen?: () => void;
}) {
  const totalN = totalNodeCount ?? nodeCount;
  const totalL = totalLinkCount ?? linkCount;
  const filteredNodes = nodeCount !== totalN;
  const filteredLinks = linkCount !== totalL;
  const nodeLabel = filteredNodes
    ? `${nodeCount.toLocaleString()} / ${totalN.toLocaleString()} subjects`
    : `${nodeCount.toLocaleString()} ${nodeCount === 1 ? 'subject' : 'subjects'}`;
  const linkLabel = filteredLinks
    ? `${linkCount.toLocaleString()} / ${totalL.toLocaleString()} strands`
    : `${linkCount.toLocaleString()} ${linkCount === 1 ? 'strand' : 'strands'}`;
  const effectiveHopCeiling = hopCeiling ?? maxAvailableHop;

  return (
    <>
      <div className={styles.toolbar}>
        {onDimChange ? (
          <SegmentedControl
            value={dim}
            onValueChange={(v) => onDimChange(v as Dim)}
            options={['belief', '3d', '2d']}
            label="Projection"
          />
        ) : null}
        {onHopsChange && hops != null ? (
          <Field label="hops" layout="row" htmlFor="web-hops">
            <Input
              id="web-hops"
              type="number"
              min={1}
              max={hopsMax}
              value={hops}
              onChange={(e) => onHopsChange(clamp(Number(e.target.value) || 1, 1, hopsMax))}
              aria-label="Hop depth"
            />
          </Field>
        ) : null}
        {onFanoutChange && fanout != null ? (
          <Field label="fanout" layout="row" htmlFor="web-fanout">
            <Input
              id="web-fanout"
              type="number"
              min={2}
              max={fanoutMax}
              value={fanout}
              onChange={(e) => onFanoutChange(clamp(Number(e.target.value) || 8, 2, fanoutMax))}
              aria-label="Fanout per parent"
            />
          </Field>
        ) : null}
        {onMaxNodesChange && maxNodes != null ? (
          <Field label="capacity" layout="row" htmlFor="web-max-nodes">
            <Input
              id="web-max-nodes"
              type="number"
              min={32}
              max={maxNodesMax}
              step={32}
              value={maxNodes}
              onChange={(e) => onMaxNodesChange(clamp(Number(e.target.value) || 32, 32, maxNodesMax))}
              aria-label="Maximum graph nodes"
            />
          </Field>
        ) : null}
        {toolbar}
        {onToggleFullscreen ? (
          <ToggleButton
            pressed={isFullscreen}
            onClick={onToggleFullscreen}
            aria-label={isFullscreen ? 'Exit fullscreen graph' : 'Enter fullscreen graph'}
          >
            {isFullscreen ? 'Exit fullscreen' : 'Fullscreen'}
          </ToggleButton>
        ) : null}
        <Muted className={styles.legend}>
          {`${nodeLabel} · ${linkLabel} · reaches ${maxHop} ${maxHop === 1 ? 'hop' : 'hops'} out`}
          {orphanCount > 0 ? ` · ${orphanCount.toLocaleString()} disconnected ${orphanMode === 'ghost' ? 'ghosted' : 'hidden'}` : ''}
          {expanded ? '' : ' · expand to walk further'}
        </Muted>
      </div>
      {(totalN > 1 || availableTiers.length > 0 || hasNullBelief) ? (
        <div className={styles.clientFilters} role="group" aria-label="Client-side view filters">
          {onHopCeilingChange && maxAvailableHop > 1 ? (
            <label className={styles.filterGroup}>
              <span className={styles.filterLabel}>Max hop</span>
              <input
                type="range"
                className={styles.hopRange}
                min={1}
                max={maxAvailableHop}
                step={1}
                value={effectiveHopCeiling}
                onChange={(e) => {
                  const val = Number(e.target.value);
                  onHopCeilingChange(val >= maxAvailableHop ? null : val);
                }}
                aria-label="Client hop depth ceiling"
              />
              <span className={styles.relationCount}>{effectiveHopCeiling}/{maxAvailableHop}</span>
            </label>
          ) : null}
          {onToggleTier && availableTiers.length > 1 ? (
            <div className={styles.filterGroup} role="group" aria-label="Filter visible tiers">
              <span className={styles.filterLabel}>Tiers</span>
              {availableTiers.map(([bucket, count]) => (
                <ToggleButton
                  key={bucket}
                  className={styles.relation}
                  pressed={!hiddenTiers?.has(bucket)}
                  onClick={() => onToggleTier(bucket)}
                  title={hiddenTiers?.has(bucket) ? `Show ${tierBucketLabel(bucket)} nodes` : `Hide ${tierBucketLabel(bucket)} nodes`}
                >
                  {tierBucketLabel(bucket)} <span className={styles.relationCount}>{count}</span>
                </ToggleButton>
              ))}
            </div>
          ) : null}
          {onToggleOrphanMode && (orphanCount > 0 || orphanMode === 'ghost') ? (
            <ToggleButton
              className={styles.relation}
              pressed={orphanMode === 'ghost'}
              onClick={onToggleOrphanMode}
              title="Toggle between hiding disconnected clusters and showing them at low opacity"
            >
              {orphanMode === 'ghost' ? `Ghost orphans (${orphanCount})` : `Hide orphans (${orphanCount})`}
            </ToggleButton>
          ) : null}
          {onToggleRequireBelief && hasNullBelief ? (
            <ToggleButton
              className={styles.relation}
              pressed={requireBelief}
              onClick={onToggleRequireBelief}
              title="Hide nodes without 4D spectral belief coordinates"
            >
              Has 4D belief
            </ToggleButton>
          ) : null}
          {onSearchQueryChange ? (
            <div className={styles.filterGroup}>
              <Input
                className={styles.searchInput}
                type="search"
                value={searchQuery}
                placeholder="Highlight text or /regex/…"
                aria-label="Highlight nodes by text or regex"
                onChange={(e) => onSearchQueryChange(e.target.value)}
              />
              {searchQuery.trim() ? (
                <span className={styles.relationCount}>{searchMatchCount} match{searchMatchCount === 1 ? '' : 'es'}</span>
              ) : null}
            </div>
          ) : null}
          {egoLabel && onClearEgo ? (
            <Button type="button" size="sm" variant="ghost" onClick={onClearEgo}>
              1-hop ego: {egoLabel} ×
            </Button>
          ) : null}
        </div>
      ) : null}
      {relations.length > 0 ? (
        <div className={styles.relations} role="group" aria-label="Relations shown">
          {hidden.size > 0 && onShowAllRelations ? (
            <Button type="button" size="sm" variant="ghost" onClick={onShowAllRelations}>
              Show all ({relations.length})
            </Button>
          ) : null}
          {relations.map(([type, count]) => (
            <ToggleButton
              key={type}
              className={styles.relation}
              pressed={!hidden.has(type)}
              onClick={() => onToggleRelation(type)}
              title={hidden.has(type) ? 'Show these strands' : 'Hide these strands'}
            >
              {type === 'walk' ? 'your walk' : relationWords(type)} <span className={styles.relationCount}>{count}</span>
            </ToggleButton>
          ))}
        </div>
      ) : null}
      <details className={styles.key}>
        <summary>How to read this</summary>
        <ul>
          <li>Each dot is one distinct content-addressed entity, colored by hop distance (amber = center, teal = 1 hop, sky blue = 2 hops, violet = 3 hops, slate = 4+, red = opposed/refuted).</li>
          <li>Link color distinguishes planes: teal = consensus relation, amber = containment/path, violet = witness attestation, red = opposed or refuted.</li>
          <li>Edge-family, tier-bound, and minimum-witness controls inside Graph settings run server-side before fanout; hop ceiling, tier pills, relation toggles, and reachability orphan pruning run instantly on the fetched subgraph.</li>
          <li>{beliefMode
            ? 'Belief places connected subjects along their spectral standing direction with a minimum separation floor so tightly clustered subjects stay readable. Use "Has 4D belief" to hide unpositioned entities.'
            : 'The force layout keeps related entities near each other. Distance does not establish a claim.'}</li>
          <li>{dim !== '2d'
            ? 'Move with WASD or arrow keys, Q/E to turn, PgUp/PgDn for up/down. Click a subject to focus (1-hop ego); double-click to open it.'
            : 'Drag to pan, scroll to zoom. Single-click a subject for 1-hop ego focus; double-click to open it.'}</li>
        </ul>
      </details>
      {walkSteps > 0 ? (
        <Muted className={styles.overlayNote}>Walk path overlay ({walkSteps} steps)</Muted>
      ) : null}
    </>
  );
}
