import { useMemo } from 'react';
import { Chip, IconButton, Muted, Table, Td, Th, Tooltip, TooltipContent, TooltipTrigger } from '@ui';
import { EntityLink } from '../../components/EntityLink';
import type { ExploreEntityResponse, LabeledEvidenceItem } from '../../types';
import evidenceStyles from '../../components/EvidenceTable.module.css';

function formatMu(value: number | null | undefined): string | null {
  if (value === null || value === undefined) return null;
  return Number.isFinite(value) ? value.toFixed(1) : null;
}

function splitSources(label: string): string[] {
  return label.split(',').map((s) => s.trim()).filter(Boolean);
}

async function copyText(text: string) {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    /* clipboard unavailable */
  }
}

function groupEvidence(items: LabeledEvidenceItem[]) {
  const map = new Map<string, LabeledEvidenceItem[]>();
  for (const item of items) {
    const key = item.type_label || 'claim';
    const bucket = map.get(key);
    if (bucket) bucket.push(item);
    else map.set(key, [item]);
  }
  return [...map.entries()].sort((a, b) => b[1].length - a[1].length);
}

export function ProvenanceTab({ entity }: { entity: ExploreEntityResponse }) {
  const grouped = useMemo(() => groupEvidence(entity.evidence), [entity.evidence]);

  const distinct = useMemo(() => {
    const ids = entity.evidence.map(row => row.claim_id);
    return ids.every(Boolean) ? new Set(ids).size : null;
  }, [entity.evidence]);
  const more = entity.scan?.evidence_truncated;

  return (
    <div className={evidenceStyles.evidence}>
      <Muted>Testimony · {entity.evidence.length.toLocaleString()} of {entity.evidence_count?.toLocaleString() ?? 'unknown'} rows loaded
        {more == null ? ' · coverage unknown' : more ? ' · more available' : ' · complete'}</Muted>
      <Muted>{entity.scan && entity.scan.evidence_limit != null ? 'Outgoing testimony' : entity.scan ? 'Both directions' : 'Direction unknown'}
        {distinct != null && ` · ${distinct.toLocaleString()} distinct claims loaded`}</Muted>
      {!entity.evidence.length && <Muted>No testimony loaded.</Muted>}
      {grouped.map(([relation, items]) => (
        <section key={relation} className={evidenceStyles.group}>
          <h4 className={evidenceStyles.groupTitle}>
            {relation}
            <span className={evidenceStyles.groupCount}>{items.length} loaded</span>
          </h4>
          <Table className={evidenceStyles.table}>
            <thead>
              <tr>
                <Th>Object</Th>
                <Th>μ</Th>
                <Th>Wit</Th>                <Th>Records</Th>                <Th>Recorded outcome</Th>
                <Th>Sources</Th>
                <Th aria-label="Actions" />
              </tr>
            </thead>
            <tbody>
              {items.map((item) => {
                const mu = formatMu(item.eff_mu);
                const witnesses = item.witness_count;
                const sources = item.source_id ? [item.source_label] : splitSources(item.source_label);                const mean = item.games != null && item.games > 0 && item.score != null ? item.score / item.games : null;
                return (
                  <tr key={`${item.claim_id ?? `${item.type_id}-${item.object_id}`}-${item.source_id ?? ''}`}>
                    <Td className={evidenceStyles.object}>
                      <EntityLink idHex={item.object_id} label={item.object_label} />
                    </Td>
                    <Td className={evidenceStyles.num}>{mu ?? '—'}</Td>
                    <Td className={evidenceStyles.num}>{witnesses != null && witnesses > 0 ? witnesses : '—'}</Td>                    <Td className={evidenceStyles.num}>{item.games?.toLocaleString() ?? '—'}</Td>                    <Td title="Mean recorded outcome: 0 is refutation, 1 is confirmation; intermediate values retain the recorded mixture.">{mean === 1 ? 'Confirms' : mean === 0 ? 'Refutes' : mean != null ? `Mean ${mean.toFixed(3)}` : '—'}</Td>
                    <Td className={evidenceStyles.sources}>
                      {sources.length > 0
                        ? sources.map((s) => (
                            <Chip key={s} variant="source">{item.source_id ? <EntityLink idHex={item.source_id} label={s} /> : s}</Chip>
                          ))
                        : '—'}
                    </Td>
                    <Td className={evidenceStyles.actions}>
                      <Tooltip>
                        <TooltipTrigger asChild>
                          <IconButton
                            type="button"
                            variant="ghost"
                            aria-label={`Copy reference for ${item.object_label}`}
                            onClick={() => void copyText(item.object_id)}
                          >
                            ⧉
                          </IconButton>
                        </TooltipTrigger>
                        <TooltipContent>Copy object reference</TooltipContent>
                      </Tooltip>
                    </Td>
                  </tr>
                );
              })}
            </tbody>
          </Table>
        </section>
      ))}
    </div>
  );
}
