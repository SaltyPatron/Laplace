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
import { ErrorText, LoadingText, Panel, Table, useReadResource } from '@ui';

type Neighbors = Awaited<ReturnType<typeof exploreNeighbors>>['neighbors'];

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
  const [neighbors, setNeighbors] = useState<{ id: string; list: Neighbors } | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const loaded = neighbors?.id === id ? neighbors.list : null;

  async function loadNeighbors() {
    setFailure(null);
    try {
      const n = await exploreNeighbors(id, 12, { tenant, quoteId });
      setNeighbors({ id, list: n.neighbors });
    } catch (e) {
      setFailure(e);
    }
  }

  // Structural neighbours are shape neighbours with real S³ coordinates; nothing is placed without one.
  const extra = useMemo((): GlomeNode[] => (loaded?.structural ?? [])
    .filter((n) => n.x != null && n.y != null && n.z != null)
    .map((n) => ({
      id: n.neighbor_id_hex ?? `nn-${n.neighbor}`,
      label: cleanNeighborLabel(n.neighbor, n.neighbor_id_hex),
      x: n.x!,
      y: n.y!,
      z: n.z!,
      radius: n.radius ?? 0.8,
      kind: 'neighbor' as const,
    })), [loaded]);

  if (read.error) return <ErrorText>{describeFailure(read.error).message}</ErrorText>;
  if (!read.data) return <LoadingText>Reading placement…</LoadingText>;
  return <>
    {failure != null && <ErrorText>{describeFailure(failure).message}</ErrorText>}
    <GlomeTab entity={read.data} neighborMode={mode} neighborsUnlocked={loaded != null} glomeExtraNodes={extra}
      walkHighlight={[]} onNeighborModeChange={setMode} onLoadNeighbors={() => void loadNeighbors()} />
    {loaded && loaded.structural.length > 0 && (
      <Panel title="Nearest 4-D structural neighbors">
        <Table>
          <thead>
            <tr>
              <th scope="col">#</th>
              <th scope="col">Entity</th>
              <th scope="col">Geodesic</th>
              <th scope="col">Fréchet</th>
              <th scope="col">Radius ‖c‖₂</th>
            </tr>
          </thead>
          <tbody>
            {loaded.structural.map((n, idx) => {
              const display = cleanNeighborLabel(n.neighbor, n.neighbor_id_hex);
              return (
                <tr key={`${n.neighbor_id_hex ?? n.neighbor}-${idx}`}>
                  <td>{idx + 1}</td>
                  <td>
                    {n.neighbor_id_hex
                      ? <RouterLink to={`/explore/entity/${n.neighbor_id_hex}`}>{display}</RouterLink>
                      : display}
                  </td>
                  <td>{n.geodesic.toFixed(5)}</td>
                  <td>{n.frechet != null ? n.frechet.toFixed(5) : '—'}</td>
                  <td>{n.radius != null ? n.radius.toFixed(4) : '—'}</td>
                </tr>
              );
            })}
          </tbody>
        </Table>
      </Panel>
    )}
  </>;
}
