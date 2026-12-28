import { useState } from 'react';
import { Button, Field, Input, Muted, Stack } from '@ui';
import type { ExploreExportRequestBody } from '../api';
import type { BillingReceipt, GraphEdgeFamily } from '../types';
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
  const [membersLimit, setMembersLimit] = useState('');
  const [peersLimit, setPeersLimit] = useState('');
  const [hops, setHops] = useState('0');
  const [fanout, setFanout] = useState('24');
  const [maxNodes, setMaxNodes] = useState('');
  const [families, setFamilies] = useState<GraphEdgeFamily[]>(['consensus', 'attestation', 'path']);
  const [minTier, setMinTier] = useState('');
  const [maxTier, setMaxTier] = useState('');
  const [minWitnesses, setMinWitnesses] = useState('');
  const parsedHops = parseOptionalInt(hops) ?? 0;

  const invalidLimit = !full && [consensusLimit, evidenceLimit, membersLimit, peersLimit].some(s => {
    const n = parseOptionalInt(s);
    return !!s && (n == null || n < -1 || n >= 2147483647);
  });

  function toggleFamily(fam: GraphEdgeFamily) {
    setFamilies((prev) => {
      const has = prev.includes(fam);
      if (has && prev.length === 1) return prev;
      return has ? prev.filter((f) => f !== fam) : [...prev, fam];
    });
  }

  function buildBody(): ExploreExportRequestBody {
    return {
      full,
      consensus_limit: full ? -1 : parseOptionalInt(consensusLimit),
      evidence_limit: full ? -1 : parseOptionalInt(evidenceLimit),
      members_limit: full ? -1 : parseOptionalInt(membersLimit),
      peers_limit: full ? -1 : parseOptionalInt(peersLimit),
      include_members: true,
      include_peers: true,
      include_graph: parsedHops > 0,
      hops: parsedHops,
      fanout: parseOptionalInt(fanout) ?? 24,
      max_nodes: parseOptionalInt(maxNodes),
      families: parsedHops > 0 && families.length > 0 && families.length < 3 ? families : undefined,
      min_tier: parsedHops > 0 ? parseOptionalInt(minTier) : undefined,
      max_tier: parsedHops > 0 ? parseOptionalInt(maxTier) : undefined,
      min_witnesses: parsedHops > 0 ? parseOptionalInt(minWitnesses) : undefined,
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
        Full scan of claims, testimony, member links and peer links
      </label>
      <Muted>Peers include attested links ranked by confidence, followed by unscored containers. Tree limits apply separately.</Muted>
      <div className={styles.controls}>
        {!full && (
          <>
            <Field label="Consensus limit (-1 = all)">
              <Input type="number" min={-1} value={consensusLimit} placeholder="120" onChange={(e) => setConsensusLimit(e.target.value)} />
            </Field>
            <Field label="Evidence limit (-1 = all)">
              <Input type="number" min={-1} value={evidenceLimit} placeholder="80" onChange={(e) => setEvidenceLimit(e.target.value)} />
            </Field>
            <Field label="Member links (-1 = all)">
              <Input type="number" min={-1} value={membersLimit} placeholder="100" onChange={(e) => setMembersLimit(e.target.value)} />
            </Field>
            <Field label="Peer links (-1 = all)">
              <Input type="number" min={-1} value={peersLimit} placeholder="48" onChange={(e) => setPeersLimit(e.target.value)} />
            </Field>
          </>
        )}
        <Field label="Tree hops">
          <Input type="number" min={0} value={hops} placeholder="0" onChange={(e) => setHops(e.target.value)} />
        </Field>
        <Field label="Fanout / subject">
          <Input type="number" min={1} value={fanout} placeholder="24" onChange={(e) => setFanout(e.target.value)} />
        </Field>
        <Field label="Max tree nodes">
          <Input type="number" min={1} value={maxNodes} placeholder="Auto" onChange={(e) => setMaxNodes(e.target.value)} />
        </Field>
        {parsedHops > 0 && (
          <>
            <Field label="Min tier">
              <Input type="number" min={0} max={16} value={minTier} placeholder="any" onChange={(e) => setMinTier(e.target.value)} />
            </Field>
            <Field label="Max tier">
              <Input type="number" min={0} max={16} value={maxTier} placeholder="any" onChange={(e) => setMaxTier(e.target.value)} />
            </Field>
            <Field label="Min witnesses">
              <Input type="number" min={0} value={minWitnesses} placeholder="0" onChange={(e) => setMinWitnesses(e.target.value)} />
            </Field>
          </>
        )}
      </div>
      {parsedHops > 0 && (
        <div className={styles.controls}>
          <label className={styles.toggle}>
            <input type="checkbox" checked={families.includes('consensus')} onChange={() => toggleFamily('consensus')} /> Consensus claims
          </label>
          <label className={styles.toggle}>
            <input type="checkbox" checked={families.includes('attestation')} onChange={() => toggleFamily('attestation')} /> Witness attestations
          </label>
          <label className={styles.toggle}>
            <input type="checkbox" checked={families.includes('path')} onChange={() => toggleFamily('path')} /> Paths &amp; constituents
          </label>
        </div>
      )}
      {invalidLimit && <Muted>Use −1 for all rows or a whole number from 0 to 2147483646.</Muted>}
      {!confirmed ? (
        <Button variant="ghost" onClick={() => setConfirmed(true)}>Review export scope</Button>
      ) : (
        <>
          <Muted>{full ? 'All claims, testimony and links.' :
            `Requested limits · ${consensusLimit || '120'} claims per direction · ${evidenceLimit || '80'} outgoing testimony rows · ${membersLimit || '100'} member links · ${peersLimit || '48'} peer links. −1 includes all rows.`}
            {parsedHops ? ` Tree walk · ${parsedHops} hops.` : ' No tree walk.'}</Muted>
          <Button disabled={busy || invalidLimit} loading={busy} onClick={() => onExport(buildBody())}>
            {busy ? 'Exporting…' : 'Confirm download (recipe.export)'}
          </Button>
        </>
      )}
      {receipt ? (
        <Muted>
          Charged {receipt.amount_cents / 100} {receipt.currency} — {receipt.service_id} ({receipt.quote_id.slice(0, 12)}…)
        </Muted>
      ) : null}
    </Stack>
  );
}
