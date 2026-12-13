import { useEffect, useMemo, useState } from 'react';
import { Panel, Range, Stack } from '@ui';
import { GatePrompt } from '../../components/GatePrompt';
import {
  GlomeCanvas,
  ordinalColor,
  physicalitiesToNodes,
  type GlomeNode,
} from '../../glome/GlomeCanvas';
import type { ExploreEntityResponse } from '../../types';
import type { NeighborMode } from './types';
import styles from './GlomeTab.module.css';

const identityLabel = (idHex: string) => `Entity · ${idHex.slice(0, 12)}`;

export function GlomeTab({
  entity,
  neighborMode,
  neighborsUnlocked,
  glomeExtraNodes,
  walkHighlight,
  onNeighborModeChange,
  onLoadNeighbors,
}: {
  entity: ExploreEntityResponse;
  neighborMode: NeighborMode;
  neighborsUnlocked: boolean;
  glomeExtraNodes: GlomeNode[];
  walkHighlight: string[];
  onNeighborModeChange: (mode: NeighborMode) => void;
  onLoadNeighbors: () => void;
}) {
  const [tier, setTier] = useState<number | null>(null);
  const multi = entity.physicalities.length > 1;
  const active = multi ? entity.physicalities.find(p => p.tier === tier && p.vertices) : undefined;
  const packed = useMemo(() => (multi ? active?.vertices ?? [] : entity.packed_vertices ?? [])
    .filter(v => v.child_id_hex !== entity.id_hex), [active, multi, entity.packed_vertices, entity.id_hex]);
  const realized = useMemo(() => {
    const vertices = entity.realized_vertices ?? [];
    if (!multi) return vertices.filter(v => v.child_id_hex !== entity.id_hex);
    // Coordinates belong to the child ID. The chosen path supplies order and multiplicity.
    const positions = new Map(vertices.map(v => [v.child_id_hex, v]));
    if (!packed.every(v => positions.has(v.child_id_hex))) return [];
    return packed.map(v => ({...positions.get(v.child_id_hex)!, ordinal:v.ordinal}));
  }, [entity.realized_vertices, entity.id_hex, multi, packed]);
  // One slider stop per logical occurrence. Keep the canvas keyed by the
  // packed vertex and avoid allocating an entry for every repeated child.
  const spans = useMemo(() => {
    let end = 0;
    const vertices = packed.length ? packed : realized.map(v => ({ordinal:v.ordinal, run_length:1}));
    return vertices.map(v => {
      const start = end + 1;
      end += v.run_length;
      return {start, end, vertex:v.ordinal};
    });
  }, [packed, realized]);
  const extent = spans.at(-1)?.end ?? 0;
  const maxOrd = Number.isSafeInteger(extent) ? extent : 0;
  const [selectedOrdinal, setSelectedOrdinal] = useState<number | null>(null);

  const constituentLabels = useMemo(() => {
    const labels = new Map<string, string>();
    for (const c of entity.constituents ?? []) {
      if (c.child_label) labels.set(c.child_id_hex, c.child_label);
    }
    return labels;
  }, [entity.constituents]);

  useEffect(() => {
    setSelectedOrdinal(null);
  }, [entity.id_hex, tier]);

  const placementPrimary = useMemo(
    () => physicalitiesToNodes(active ? [active] : multi ? [] : entity.physicalities, entity.label, entity.id_hex),
    [active, multi, entity.physicalities, entity.label, entity.id_hex],
  );

  const placementConstituents = useMemo((): GlomeNode[] => {
    const parentId = placementPrimary[0]?.id;
    return realized.map((v) => ({
      id: `real-${v.ordinal}-${v.child_id_hex}`,
      label: v.child_label || identityLabel(v.child_id_hex),
      x: v.x,
      y: v.y,
      z: v.z,
      m: v.m,
      radius: v.radius,
      ordinal: v.ordinal,
      parentId,
      kind: 'constituent' as const,
      color: ordinalColor(v.ordinal, spans.length),
    }));
  }, [realized, placementPrimary, spans.length]);

  const placementNodes = useMemo(() => {
    const extras = neighborMode === 'structural' && neighborsUnlocked ? glomeExtraNodes : [];
    return [...placementPrimary, ...placementConstituents, ...extras];
  }, [placementPrimary, placementConstituents, glomeExtraNodes, neighborMode, neighborsUnlocked]);

  const selectedChip = useMemo(() => {
    if (selectedOrdinal == null) return null;
    const vertex = spans.find(span => span.end >= selectedOrdinal)?.vertex;
    const r = realized.find(v => v.ordinal === vertex);
    const p = packed.find(v => v.ordinal === vertex);
    if (!p && !r) return null;
    const selectedId = r?.child_id_hex ?? p?.child_id_hex ?? entity.id_hex;
    return {
      label: r?.child_label
        ?? (p ? constituentLabels.get(p.child_id_hex) : null)
        ?? identityLabel(selectedId),
      vertex, ordinal: selectedOrdinal,
      runLength: p?.run_length ?? 1,
    };
  }, [selectedOrdinal, realized, packed, spans, constituentLabels, entity.id_hex]);


  return (
    <Panel title="Physicality trajectory" fill expandable>
      {multi && <label>Physicality tier{' '}
        <select value={active?.tier ?? ''} onChange={event => setTier(event.target.value === '' ? null : Number(event.target.value))}>
          <option value="">Select a path</option>
          {entity.physicalities.map((p,index) => <option key={index} value={p.tier ?? ''} disabled={p.tier == null || !p.vertices}>
            Tier {p.tier ?? 'unavailable'} · {p.n_constituents} parts
          </option>)}
        </select>
      </label>}
      <Stack gap={3} className={styles.body} tabIndex={0} role="group" aria-label="Physicality trajectory navigation"
        onKeyDown={(event) => {
          if (event.target !== event.currentTarget || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
          if (maxOrd < 1 || (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight')) return;
          event.preventDefault();
          const direction = event.key === 'ArrowRight' ? 1 : -1;
          setSelectedOrdinal((previous) => Math.max(1, Math.min(maxOrd, (previous ?? (direction > 0 ? 0 : 1)) + direction)));
        }}>
        <div className={styles.panes}>
          {/* Packed path vertices carry ID bits, not geometry; drawing them as coordinates is meaningless. Only real placement is shown. */}
          <section className={styles.pane}>
            <header className={styles.paneHead}>
              <h3 className={styles.paneTitle}>Placement</h3>
              <p className={styles.paneCaption}>Derived 4-D placement and ordered trajectory</p>
            </header>
            {multi && !active ? <p>Select a recorded tier to view its path. Tiers without ordered vertices are unavailable.</p>
              : packed.length > 0 && realized.length === 0 ? <p>Complete coordinates for this path are unavailable.</p>
              : placementNodes.length === 0 ? (
              <div className={styles.emptyPane}>No physicality coord for this entity.</div>
            ) : (
              <GlomeCanvas
                nodes={placementNodes}
                projection="placement"
                highlightIds={walkHighlight}
                highlightOrdinal={selectedChip?.vertex ?? null}
                onSelectOrdinal={vertex => setSelectedOrdinal(spans.find(span => span.vertex === vertex)?.start ?? null)}
                fill
                staggerMs={120}
                note="4-D B⁴ projection — sequential trajectory path connects ordered constituents; spoke links connect to the parent centroid."
              />
            )}
          </section>
        </div>

        <div className={styles.scrub}>
          <label className={styles.scrubLabel} htmlFor="fold-ordinal">
            Ordinal
          </label>
          <Range
            id="fold-ordinal"
            className={styles.scrubRange}
            min={1}
            max={Math.max(1, maxOrd)}
            value={selectedOrdinal ?? 1}
            disabled={maxOrd < 1}
            onChange={(e) => setSelectedOrdinal(Number(e.target.value))}
          />
          <div className={styles.chip}>
            {selectedChip
              ? <>{selectedChip.label} · ord {selectedChip.ordinal}
                  {selectedChip.runLength > 1 ? ` · rle ${selectedChip.runLength}` : ''}</>
              : <span className={styles.chipMuted}>Use ← → or drag to inspect a logical position</span>}
          </div>
        </div>

        <div className={styles.overlayRow}>
          {!neighborsUnlocked ? (
            <GatePrompt
              serviceId="nn"
              label="Load 4-D structural nearest neighbors on Placement."
              receipt={null}
              onReady={() => { onNeighborModeChange('structural'); onLoadNeighbors(); }}
            />
          ) : (
            <p className={styles.hint}>
              Structural 4-D nearest neighbors overlaid on Placement ({glomeExtraNodes.length} neighbors).
            </p>
          )}
        </div>
      </Stack>
    </Panel>
  );
}
