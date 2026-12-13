import { useMemo, useState } from 'react';
import { Link as RouterLink } from 'react-router-dom';
import { describeFailure } from '../../api/client';
import { readEntity } from '../../data/facets';
import { exploreNeighbors } from '../../explore/api';
import { GlomeTab } from '../../explore/entity/tabs/GlomeTab';
import type { NeighborMode } from '../../explore/entity/tabs/types';
import type { GlomeNode } from '../../explore/glome/GlomeCanvas';
import { useExploreStore } from '../../explore/store';
import { useAppStore } from '../../store';
import { ErrorText, LoadingText, Panel, ReadStatus, useReadResource } from '@ui';
import { ResultWorkspace } from '../../ui/composites/ResultWorkspace/ResultWorkspace';
import { captureRows } from '../../ui/lib/resultRows';

const cleanNeighborLabel = (label: string, idHex?: string | null) => {
  const trimmed = (label ?? '').trim();
  if (trimmed && !/^[0-9a-f]{32}$/i.test(trimmed)) return trimmed;
  const hex = (idHex ?? trimmed).toLowerCase();
  return hex.length >= 12 ? `Entity · ${hex.slice(0, 12)}` : (trimmed || 'Entity');
};

/** Real 4-D placement of the subject and the realized path through its parts. Shape only; never meaning. */
export default function PlacementLens({ id }: { id: string }) {
  const { tenant, quoteId: appQuote } = useAppStore();
  const exploreQuote = useExploreStore((s) => s.quoteId);
  const quoteId = exploreQuote || appQuote;
  const read = useReadResource({ key: JSON.stringify(['entity', id, tenant, quoteId]), read: (signal) => readEntity(id, { tenant, quoteId, signal }) });
  const [mode, setMode] = useState<NeighborMode>('structural');
  const neighbors = useReadResource({
    key: JSON.stringify(['placement-neighbors', id, tenant]), enabled: false,
    read: async signal => {
      const result = await exploreNeighbors(id, 12, {
        tenant, signal, quoteId: useExploreStore.getState().quoteId || appQuote,
      });
      if (result.neighbors.id_hex.toLowerCase() !== id.toLowerCase()) throw new Error('Neighbor subject does not match this selection.');
      const rows = result.neighbors.structural;
      return captureRows(rows, `Derived distances for up to 12 neighbors.${rows.length >= 12 ? ' More may exist.' : ''}`,
        { subject_id: id, requested_limit: 12 });
    },
  });
  const loaded = neighbors.data;
  const extra = useMemo((): GlomeNode[] => (loaded?.rows ?? [])
    .filter(n => n.neighbor_id_hex && n.x != null && n.y != null && n.z != null && n.m != null && n.radius != null)
    .map(n => ({
      id: n.neighbor_id_hex!, label: cleanNeighborLabel(n.neighbor, n.neighbor_id_hex),
      x: n.x!, y: n.y!, z: n.z!, m: n.m!, radius: n.radius!, kind: 'neighbor' as const,
    })), [loaded]);

  if (read.error) return <ErrorText>{describeFailure(read.error).message}</ErrorText>;
  if (!read.data) return <LoadingText>Reading placement…</LoadingText>;
  return <>
    <ReadStatus resource={neighbors} label="Placement neighbors" />
    <GlomeTab entity={read.data} neighborMode={mode} neighborsUnlocked={loaded != null} glomeExtraNodes={extra}
      walkHighlight={[]} onNeighborModeChange={setMode} onLoadNeighbors={() => void neighbors.refresh()} />
    {loaded && <Panel title="Nearest 4-D structural neighbors" expandable>
      {extra.length < loaded.rows.length && <p>{loaded.rows.length - extra.length} rows lack an ID or complete geometry and are omitted from the overlay.</p>}
      <ResultWorkspace compact scopeKey={loaded.id} label="Structural neighbors" snapshot={loaded}
        rowLabel={n => cleanNeighborLabel(n.neighbor, n.neighbor_id_hex)}
        columns={[
          {key:'neighbor',label:'Entity',render:n => n.neighbor_id_hex
            ? <RouterLink to={`/explore/entity/${n.neighbor_id_hex}`}>{cleanNeighborLabel(n.neighbor, n.neighbor_id_hex)}</RouterLink>
            : n.neighbor},
          {key:'geodesic',label:'Geodesic'}, {key:'frechet',label:'Fréchet'}, {key:'radius',label:'Radius'},
        ]} />
    </Panel>}
  </>;
}
