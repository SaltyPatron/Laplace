import { useState } from 'react';
import { Button, Field, Input, Muted, Stack } from '@ui';
import type { ExploreExportRequestBody } from '../api';
import type { BillingReceipt } from '../types';
import styles from './ExportPanel.module.css';

function parseOptionalInt(raw: string): number | undefined {
  const trimmed = raw.trim();
  if (!trimmed) return undefined;
  const n = Number(trimmed);
  return Number.isInteger(n) ? n : undefined;
}

export function ExportPanel({
  busy,
  onExport,
  receipt,
  witnessRows,
  consensusRows,
}: {
  busy: boolean;
  onExport: (options?: ExploreExportRequestBody) => void;
  receipt?: BillingReceipt | null;
  witnessRows?: number;
  consensusRows?: number;
}) {
  const [confirmed, setConfirmed] = useState(false);
  const [full, setFull] = useState(true);
  const [consensusLimit, setConsensusLimit] = useState('');
  const [evidenceLimit, setEvidenceLimit] = useState('');
  const [hops, setHops] = useState('0');
  const [fanout, setFanout] = useState('24');
  const [maxNodes, setMaxNodes] = useState('');

  function buildBody(): ExploreExportRequestBody {
    const parsedHops = parseOptionalInt(hops) ?? 0;
    return {
      full,
      consensus_limit: full ? -1 : parseOptionalInt(consensusLimit),
      evidence_limit: full ? -1 : parseOptionalInt(evidenceLimit),
      members_limit: full ? -1 : undefined,
      peers_limit: full ? -1 : undefined,
      include_members: true,
      include_peers: true,
      include_graph: parsedHops > 0,
      hops: parsedHops,
      fanout: parseOptionalInt(fanout) ?? 24,
      max_nodes: parseOptionalInt(maxNodes),
    };
  }

  return (
    <Stack gap={3}>
      <Muted>
        Download a JSON bundle: entity, consensus neighborhood, spiders, evidence, geometry, cross-links, and optional tree walk.
      </Muted>
      {(witnessRows != null || consensusRows != null) ? (
        <Muted>
          Current page summary: {consensusRows?.toLocaleString() ?? '—'} loaded consensus rows,{' '}
          {witnessRows?.toLocaleString() ?? '—'} total witness rows (recipe.export metered).
        </Muted>
      ) : null}
      <label className={styles.toggle}>
        <input type="checkbox" checked={full} onChange={(e) => setFull(e.target.checked)} />
        Full scan (unbounded — export every claim, spider, and witness row without top-k caps)
      </label>
      <div className={styles.controls}>
        {!full && (
          <>
            <Field label="Consensus limit (-1 = all)">
              <Input type="number" min={-1} value={consensusLimit} placeholder="120" onChange={(e) => setConsensusLimit(e.target.value)} />
            </Field>
            <Field label="Evidence limit (-1 = all)">
              <Input type="number" min={-1} value={evidenceLimit} placeholder="80" onChange={(e) => setEvidenceLimit(e.target.value)} />
            </Field>
          </>
        )}
        <Field label="Tree hops (0–8)">
          <Input type="number" min={0} max={8} value={hops} placeholder="0" onChange={(e) => setHops(e.target.value)} />
        </Field>
        <Field label="Fanout / subject">
          <Input type="number" min={1} value={fanout} placeholder="24" onChange={(e) => setFanout(e.target.value)} />
        </Field>
        <Field label="Max tree nodes">
          <Input type="number" min={1} value={maxNodes} placeholder="Auto" onChange={(e) => setMaxNodes(e.target.value)} />
        </Field>
      </div>
      {!confirmed ? (
        <Button variant="ghost" onClick={() => setConfirmed(true)}>Review export estimate</Button>
      ) : (
        <Button disabled={busy} loading={busy} onClick={() => onExport(buildBody())}>
          {busy ? 'Exporting…' : 'Confirm download (recipe.export)'}
        </Button>
      )}
      {receipt ? (
        <Muted>
          Charged {receipt.amount_cents / 100} {receipt.currency} — {receipt.service_id} ({receipt.quote_id.slice(0, 12)}…)
        </Muted>
      ) : null}
    </Stack>
  );
}
