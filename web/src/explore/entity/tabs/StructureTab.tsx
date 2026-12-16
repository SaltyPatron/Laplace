import { Button, Muted, Panel, Stack, Table, Td, Th } from '@ui';
import { exploreContainers, exploreDecompose } from '../../api';
import { EntityLink } from '../../components/EntityLink';
import { StoredBranch } from '../../components/StoredBranch';
import { GatePrompt } from '../../components/GatePrompt';
import type { ExploreEntityPreviewResponse, ExploreEntityResponse } from '../../types';
import { decomposableSurface } from '../decomposeSurface';
import styles from '../EntityDetail.module.css';

export function StructureTab({
  entity,
  preview,
  decomposeNodes,
  decomposeBusy,
  containersUnlocked,
  containers,
  onDecompose,
  onLoadContainers,
}: {
  entity: ExploreEntityResponse;
  preview: ExploreEntityPreviewResponse | null;
  decomposeNodes: Awaited<ReturnType<typeof exploreDecompose>>['nodes'] | null;
  decomposeBusy: boolean;
  containersUnlocked: boolean;
  containers: Awaited<ReturnType<typeof exploreContainers>>['containers'] | null;
  onDecompose: () => void;
  onLoadContainers: () => void;
}) {
  const surface = decomposableSurface(entity, preview);
  const decomposable = surface !== null;
  return (
    <Stack gap={4}>
      <StoredBranch key={entity.id_hex} id={entity.id_hex} />
      <Panel title="Constituents">
        {entity.constituents.length === 0 ? (
          <Muted>None</Muted>
        ) : (
          <ul className={styles.list}>
            {entity.constituents.map((c) => (
              <li key={c.ordinal}>
                <EntityLink idHex={c.child_id_hex} label={c.child_label} />
              </li>
            ))}
          </ul>
        )}
      </Panel>

      {decomposable ? (
        <Panel title="Decompose (free)">
          <Stack gap={3}>
            <Button disabled={decomposeBusy} loading={decomposeBusy} onClick={onDecompose}>
              {decomposeBusy ? 'Decomposing…' : `Decompose "${surface}"`}
            </Button>
            {decomposeNodes ? (
              <Table>
                <thead>
                  <tr>
                    <Th>Ord</Th>
                    <Th>Tier</Th>
                    <Th>Label</Th>
                  </tr>
                </thead>
                <tbody>
                  {decomposeNodes.map((n) => (
                    <tr key={n.ordinal}>
                      <Td>{n.ordinal}</Td>
                      <Td>{n.tier}</Td>
                      <Td><EntityLink idHex={n.id_hex} label={n.label || ''} /></Td>
                    </tr>
                  ))}
                </tbody>
              </Table>
            ) : null}
          </Stack>
        </Panel>
      ) : null}

      <Panel title="Containers">
        {containersUnlocked && containers ? (
          containers.containers.length === 0 ? (
            <Muted>None</Muted>
          ) : (
            <ul className={styles.list}>
              {containers.containers.map((c) => (
                <li key={c.entity_id_hex}>
                  <EntityLink idHex={c.entity_id_hex} label={c.entity_label} /> composition tier {c.tier}
                  {c.type ? <> · {c.type}</> : null} ·{' '}
                  {c.hops} hop{c.hops === 1 ? '' : 's'}
                </li>
              ))}
            </ul>
          )
        ) : (
          <GatePrompt
            serviceId="visualization.deep_export"
            label="Expand container documents (multi-hop fan-out)."
            onReady={onLoadContainers}
          />
        )}
      </Panel>
    </Stack>
  );
}
