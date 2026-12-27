import { DeveloperCatalog } from './DeveloperCatalog';
import { useMemo, useState } from 'react';
import { Link, useSearchParams, useLocation, useNavigate } from 'react-router-dom';
import { Button, Field, Input, Muted, Panel, ReadStatus, Stack, useReadResource } from '@ui';
import { readEntity } from '../data/facets';
import { apiGet } from '../api/client';
import { buildExploreEntityPath, type ExploreEntityQuery } from '../explore/api';
import { useAppStore } from '../store';
import type { ExploreEntityPreviewResponse, ExploreEntityResponse, ExploreResolveResponse, GraphEdgeFamily } from '../explore/types';
import styles from './DeveloperRead.module.css';

const validId = /^[0-9a-f]{32}$/i;

function parseOptionalInt(raw: string): number | undefined {
  const trimmed = raw.trim();
  if (!trimmed) return undefined;
  const n = Number(trimmed);
  return Number.isInteger(n) ? n : undefined;
}

function isEntityRecord(data: unknown): data is ExploreEntityResponse {
  return typeof data === 'object' && data !== null && 'consensus_out' in data && 'evidence' in data;
}

export default function DeveloperRead() {
  const [params] = useSearchParams();
  const id = params.get('id');
  if (id !== null && !validId.test(id)) return <Panel title="Invalid entity ID">Expected 32 hexadecimal characters.</Panel>;
  return <ReadForm key={id} initial={id ?? 'cumulonimbus'} />;
}

function ReadForm({ initial }: { initial: string }) {
  const tenant = useAppStore(s => s.tenant);
  const {state} = useLocation();
  const navigate = useNavigate();
  const revision = useAppStore(s => s.authorityRevision);
  const [includeRecord, setIncludeRecord] = useState(validId.test(initial));
  const [fullScan, setFullScan] = useState(false);
  const [consensusLimit, setConsensusLimit] = useState('80');
  const [evidenceLimit, setEvidenceLimit] = useState('40');
  const [hops, setHops] = useState('0');
  const [fanout, setFanout] = useState('24');
  const [maxNodes, setMaxNodes] = useState('');
  const [families, setFamilies] = useState<GraphEdgeFamily[]>(['consensus', 'attestation', 'path']);
  const [minTier, setMinTier] = useState('');
  const [maxTier, setMaxTier] = useState('');
  const [minWitnesses, setMinWitnesses] = useState('');
  const [subject, setSubject] = useState(initial);
  const [notice, setNotice] = useState('');
  const byId = validId.test(subject.trim());
  const normalizedSubject = subject.trim();
  const parsedHops = parseOptionalInt(hops) ?? 0;

  function toggleFamily(fam: GraphEdgeFamily) {
    setFamilies(prev => {
      const has = prev.includes(fam);
      if (has && prev.length === 1) return prev;
      return has ? prev.filter(f => f !== fam) : [...prev, fam];
    });
    setNotice('');
  }

  const entityQuery: ExploreEntityQuery = {
    full: fullScan,
    consensus_limit: fullScan ? undefined : parseOptionalInt(consensusLimit),
    evidence_limit: fullScan ? undefined : parseOptionalInt(evidenceLimit),
    hops: parseOptionalInt(hops),
    fanout: parseOptionalInt(fanout),
    max_nodes: parseOptionalInt(maxNodes),
    families: parsedHops > 0 && families.length > 0 && families.length < 3 ? families : undefined,
    min_tier: parsedHops > 0 ? parseOptionalInt(minTier) : undefined,
    max_tier: parsedHops > 0 ? parseOptionalInt(maxTier) : undefined,
    min_witnesses: parsedHops > 0 ? parseOptionalInt(minWitnesses) : undefined,
  };

  const path = byId && includeRecord
    ? buildExploreEntityPath(normalizedSubject, entityQuery)
    : byId
      ? `/v1/explore/entities/${normalizedSubject.toLowerCase()}/preview`
      : `/v1/explore/resolve?reference=${encodeURIComponent(normalizedSubject)}`;

  const result = useReadResource({
    key: JSON.stringify(['developer', path]), enabled: false,
    read: async signal => {
      if (byId && includeRecord) return readEntity(normalizedSubject, { tenant, signal }, entityQuery);
      const data = await apiGet<ExploreEntityPreviewResponse | ExploreResolveResponse>(path, { tenant, signal });
      if (!validId.test(data.id_hex) || (byId && data.id_hex.toLowerCase() !== normalizedSubject.toLowerCase()))
        throw new Error('The response identity does not match the requested subject.');
      return data;
    },
  });

  async function copy() {
    try {
      await navigator.clipboard.writeText('GET ' + path);
      setNotice('Copied the request without credentials.');
    } catch { setNotice('Clipboard unavailable. Select the request above to copy it.'); }
  }

  const responseJson = useMemo(() => JSON.stringify(result.data, null, 2), [result.data]);
  const responseFile = useMemo(() => new Blob([responseJson], { type: 'application/json' }), [responseJson]);

  function download() {
    if (!result.data) return;
    const url = URL.createObjectURL(responseFile);
    const link = document.createElement('a');
    link.download = `laplace-${result.data.id_hex}.json`;
    link.href = url;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  function switchToFullRecord(idHex: string) {
    setSubject(idHex.toLowerCase());
    setIncludeRecord(true);
    setFullScan(true);
    setNotice('Loaded entity ID with full scan requested. Click Run read to fetch.');
  }

  const record = isEntityRecord(result.data) ? result.data : null;

  return <div className={styles.page}><Stack>
    <h1>Developers</h1>
    {state?.subject === initial && state.revision === revision &&
      <Button variant="ghost" onClick={() => navigate(-1)}>Return to subject</Button>}
    <Panel title="Read a subject">
      <form onSubmit={event => { event.preventDefault(); if (normalizedSubject) void result.refresh(); }}>
        <Stack>
          <Field label="Reference or entity ID">
            <Input value={subject} onChange={e => { setSubject(e.target.value); setNotice(''); }} />
          </Field>
          {byId && (
            <div className={styles.checkRow}>
              <label>
                <input type="checkbox" checked={includeRecord} onChange={event => {
                  setIncludeRecord(event.target.checked); setNotice('');
                }} /> Include physicalities, claims, and evidence
              </label>
              {includeRecord && (
                <label>
                  <input type="checkbox" checked={fullScan} onChange={event => {
                    setFullScan(event.target.checked); setNotice('');
                  }} /> Request full scan
                </label>
              )}
            </div>
          )}
          {byId && includeRecord && (
            <div className={styles.controls}>
              <Field label="Consensus limit (-1 = all)">
                <Input
                  type="number"
                  min={-1}
                  disabled={fullScan}
                  value={fullScan ? '' : consensusLimit}
                  placeholder={fullScan ? 'Unbounded (-1)' : '80'}
                  onChange={e => { setConsensusLimit(e.target.value); setNotice(''); }}
                />
              </Field>
              <Field label="Evidence limit (-1 = all)">
                <Input
                  type="number"
                  min={-1}
                  disabled={fullScan}
                  value={fullScan ? '' : evidenceLimit}
                  placeholder={fullScan ? 'Unbounded (-1)' : '40'}
                  onChange={e => { setEvidenceLimit(e.target.value); setNotice(''); }}
                />
              </Field>
              <Field label="Tree walk hops (0–8)">
                <Input
                  type="number"
                  min={0}
                  max={8}
                  value={hops}
                  placeholder="0"
                  onChange={e => { setHops(e.target.value); setNotice(''); }}
                />
              </Field>
              <Field label="Fanout per subject">
                <Input
                  type="number"
                  min={1}
                  value={fanout}
                  placeholder="24"
                  onChange={e => { setFanout(e.target.value); setNotice(''); }}
                />
              </Field>
              <Field label="Max tree nodes (optional)">
                <Input
                  type="number"
                  min={1}
                  value={maxNodes}
                  placeholder="Auto from hops & fanout"
                  onChange={e => { setMaxNodes(e.target.value); setNotice(''); }}
                />
              </Field>
              {parsedHops > 0 && (
                <>
                  <Field label="Min tier (optional)">
                    <Input
                      type="number"
                      min={0}
                      max={16}
                      value={minTier}
                      placeholder="any"
                      onChange={e => { setMinTier(e.target.value); setNotice(''); }}
                    />
                  </Field>
                  <Field label="Max tier (optional)">
                    <Input
                      type="number"
                      min={0}
                      max={16}
                      value={maxTier}
                      placeholder="any"
                      onChange={e => { setMaxTier(e.target.value); setNotice(''); }}
                    />
                  </Field>
                  <Field label="Min witnesses (claims)">
                    <Input
                      type="number"
                      min={0}
                      value={minWitnesses}
                      placeholder="0"
                      onChange={e => { setMinWitnesses(e.target.value); setNotice(''); }}
                    />
                  </Field>
                </>
              )}
            </div>
          )}
          {byId && includeRecord && parsedHops > 0 && (
            <div className={styles.checkRow}>
              <span>Walk planes (pre-fanout):</span>
              <label>
                <input type="checkbox" checked={families.includes('consensus')} onChange={() => toggleFamily('consensus')} /> Consensus claims
              </label>
              <label>
                <input type="checkbox" checked={families.includes('attestation')} onChange={() => toggleFamily('attestation')} /> Witness attestations
              </label>
              <label>
                <input type="checkbox" checked={families.includes('path')} onChange={() => toggleFamily('path')} /> Paths &amp; constituents
              </label>
            </div>
          )}
          <code>GET {path}</code>
          <Muted>
            Uses your current workspace access. Check the returned scope before exporting. Hops, fanout and the node limit control the surrounding graph.
          </Muted>
          <div className={styles.actions}>
            <Button type="submit" disabled={result.busy || !normalizedSubject}>Run read</Button>
            <Button type="button" variant="ghost" disabled={!normalizedSubject} onClick={copy}>Copy request</Button>
          </div>
          {notice && <span role="status">{notice}</span>}
        </Stack>
      </form>
      <ReadStatus resource={result} label="Subject read" />
    </Panel>
    {result.data && <Panel expandable label="Read response" title={byId && includeRecord ? 'Entity record' : byId ? 'Entity preview' : 'Resolved reference'}>
      <Stack>
        <div className={styles.actions}>
          <Link to={`/explore/entity/${result.data.id_hex}`}>Inspect {result.data.label}</Link>
          {(!byId || !includeRecord) && (
            <Button variant="ghost" onClick={() => switchToFullRecord(result.data!.id_hex)}>
              Switch to full scan for {result.data.id_hex.slice(0, 8)}…
            </Button>
          )}
          <Button variant="ghost" onClick={download}>Download response JSON</Button>
        </div>
        {record && (
          <Muted>
            {record.scan?.full ? 'Full scan requested' : 'Bounded read'} ·{' '}
            {record.consensus_out.length.toLocaleString()} outbound / {record.consensus_in.length.toLocaleString()} inbound claims ·{' '}
            {record.evidence.length.toLocaleString()} witness rows returned{record.evidence_count == null ? ' · total unavailable' : ` of ${record.evidence_count.toLocaleString()}`}
            {record.graph ? ` · tree: ${record.graph.nodes.length.toLocaleString()} nodes, ${record.graph.edges.length.toLocaleString()} edges${record.graph.truncated ? ' (max_nodes reached)' : ''}` : ''}
            {record.scan && (record.scan.consensus_out_truncated || record.scan.consensus_in_truncated || record.scan.evidence_truncated)
              ? ' · partial result, one or more limits reached'
              : ''}
          </Muted>
        )}
        <details className={styles.payload}>
          <summary>Response JSON · {responseFile.size.toLocaleString()} bytes</summary>
          <pre tabIndex={0} aria-label="Response JSON">{responseJson}</pre>
        </details>
      </Stack>
    </Panel>}
    <DeveloperCatalog />
  </Stack></div>;
}
