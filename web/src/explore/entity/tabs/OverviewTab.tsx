import { useMemo, useState } from 'react';
import { Button, ConsensusBadge, Input, Muted, Panel, Table, Td, Th, ToggleButton } from '@ui';
import { EntityLink } from '../../components/EntityLink';
import type { ExploreConsensusRow, ExploreEntityResponse } from '../../types';
import styles from '../EntityDetail.module.css';

const COLLAPSE_THRESHOLD = 6;
const COLLAPSE_PREVIEW = 3;

export function OverviewTab({ entity }: { entity: ExploreEntityResponse }) {
  const hasRelations = entity.consensus_out.length > 0 || entity.consensus_in.length > 0;
  const [hiddenPredicates, setHiddenPredicates] = useState<ReadonlySet<string>>(() => new Set());
  const [minWitnesses, setMinWitnesses] = useState(0);
  const [query, setQuery] = useState('');

  const predicateCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const row of entity.consensus_out) {
      const k = displayRelation(row.type, entity.type, row.direction);
      counts.set(k, (counts.get(k) ?? 0) + 1);
    }
    for (const row of entity.consensus_in) {
      const k = displayRelation(row.type, entity.type, row.direction);
      counts.set(k, (counts.get(k) ?? 0) + 1);
    }
    return [...counts.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  }, [entity.consensus_out, entity.consensus_in, entity.type]);

  const needle = query.trim().toLowerCase();
  const filterRows = (rows: ExploreConsensusRow[]) => rows.filter((row) => {
    const rel = displayRelation(row.type, entity.type, row.direction);
    if (hiddenPredicates.has(rel)) return false;
    if (minWitnesses > 0 && row.witnesses < minWitnesses) return false;
    if (needle && !row.entity_label.toLowerCase().includes(needle) && !rel.includes(needle)) return false;
    return true;
  });

  const filteredOut = useMemo(() => filterRows(entity.consensus_out), [entity.consensus_out, entity.type, hiddenPredicates, minWitnesses, needle]);
  const filteredIn = useMemo(() => filterRows(entity.consensus_in), [entity.consensus_in, entity.type, hiddenPredicates, minWitnesses, needle]);
  const totalCount = entity.consensus_out.length + entity.consensus_in.length;
  const visibleCount = filteredOut.length + filteredIn.length;
  const claimCount = useMemo(() => {
    const claims = [...entity.consensus_out, ...entity.consensus_in].map(row => row.claim_id_hex);
    return claims.every(Boolean) ? new Set(claims).size : null;
  }, [entity.consensus_out, entity.consensus_in]);
  const coverage = (more?: boolean) => more == null ? 'coverage unknown' : more ? 'more available' : 'complete';

  function togglePredicate(rel: string) {
    setHiddenPredicates((prev) => {
      const next = new Set(prev);
      if (next.has(rel)) next.delete(rel); else next.add(rel);
      return next;
    });
  }

  return (
    <>
      <Panel title="Recorded relations">
        <Muted>Outgoing · {entity.consensus_out.length} loaded · {coverage(entity.scan?.consensus_out_truncated)}</Muted>
        <Muted>Incoming · {entity.consensus_in.length} loaded · {coverage(entity.scan?.consensus_in_truncated)}</Muted>
        {claimCount != null && <Muted>{claimCount.toLocaleString()} distinct claims loaded</Muted>}
        {!hasRelations ? (
          <Muted>No consensus relations loaded.</Muted>
        ) : (
          <>
            {totalCount > 4 ? (
              <>
                <div className={styles.filterBar}>
                  <Input
                    type="search"
                    value={query}
                    placeholder="Filter relations or entities…"
                    aria-label="Filter recorded relations"
                    onChange={(e) => setQuery(e.target.value)}
                  />
                  {[0, 2, 3].map((w) => (
                    <ToggleButton
                      key={w}
                      className={styles.filterPill}
                      pressed={minWitnesses === w}
                      onClick={() => setMinWitnesses(w)}
                    >
                      {w === 0 ? 'All witnesses' : `≥${w} witnesses`}
                    </ToggleButton>
                  ))}
                  {(hiddenPredicates.size > 0 || minWitnesses > 0 || needle) ? (
                    <Button type="button" size="sm" variant="ghost" onClick={() => {
                      setHiddenPredicates(new Set());
                      setMinWitnesses(0);
                      setQuery('');
                    }}>
                      Reset ({visibleCount}/{totalCount} loaded)
                    </Button>
                  ) : (
                    <Muted>{visibleCount.toLocaleString()} shown</Muted>
                  )}
                </div>
                {predicateCounts.length > 1 ? (
                  <div className={styles.filterPills} role="group" aria-label="Filter predicates">
                    {predicateCounts.map(([rel, count]) => (
                      <ToggleButton
                        key={rel}
                        className={styles.filterPill}
                        pressed={!hiddenPredicates.has(rel)}
                        onClick={() => togglePredicate(rel)}
                      >
                        {rel} <span className={styles.filterCount}>{count}</span>
                      </ToggleButton>
                    ))}
                  </div>
                ) : null}
              </>
            ) : null}
            {filteredOut.length > 0 ? (
              <RelationTable title="Outgoing" rows={filteredOut} entityType={entity.type} />
            ) : null}
            {filteredIn.length > 0 ? (
              <RelationTable title="Incoming" rows={filteredIn} entityType={entity.type} />
            ) : null}
            {filteredOut.length === 0 && filteredIn.length === 0 ? (
              <Muted>No loaded relations match these filters.</Muted>
            ) : null}
          </>
        )}
      </Panel>
    </>
  );
}

function isChessPlayer(type?: string | null) {
  const normalized = (type ?? '').replaceAll('_', ' ').trim().toLowerCase();
  return normalized === 'chess player';
}

function displayRelation(type: string, entityType: string | null | undefined, direction: string) {
  const cleaned = type.replaceAll('_', ' ').trim();
  if (!cleaned) return 'value';
  // An outgoing PLAYED_BY cell from a chess player names its opponent as the object, so it
  // reads as "played against".
  if (direction === 'out' && isChessPlayer(entityType)
      && cleaned.toLowerCase() === 'played by') {
    return 'played against';
  }
  return cleaned.toLowerCase();
}

function ambiguousLabels(rows: ExploreConsensusRow[]) {
  const firstId = new Map<string, string>();
  const ambiguous = new Set<string>();
  for (const row of rows) {
    const label = row.entity_label.trim();
    if (!label) continue;
    const existing = firstId.get(label);
    if (existing === undefined) firstId.set(label, row.entity_id_hex);
    else if (existing !== row.entity_id_hex) ambiguous.add(label);
  }
  return ambiguous;
}

function relationEntityLabel(row: ExploreConsensusRow, ambiguous: Set<string>) {
  const label = row.entity_label.trim();
  if (!label) return `Entity · ${row.entity_id_hex.slice(0, 12)}`;
  // Distinct entities can share one display label; a label shared by more than one id in
  // this table carries a 12-hex id suffix so the rows stay distinguishable.
  return ambiguous.has(label)
    ? `${label} · ${row.entity_id_hex.slice(0, 12)}`
    : label;
}

function RelationTable({
  title,
  rows,
  entityType,
}: {
  title: string;
  rows: ExploreConsensusRow[];
  entityType?: string | null;
}) {
  const [expandedGroups, setExpandedGroups] = useState<ReadonlySet<string>>(() => new Set());
  const ambiguous = ambiguousLabels(rows);

  const grouped = useMemo(() => {
    const totals = new Map<string, number>();
    for (const row of rows) {
      const rel = displayRelation(row.type, entityType, row.direction);
      totals.set(rel, (totals.get(rel) ?? 0) + 1);
    }
    const seen = new Map<string, number>();
    const items: ({ kind: 'row'; row: ExploreConsensusRow; rel: string } | { kind: 'expand'; rel: string; hidden: number; total: number })[] = [];
    for (const row of rows) {
      const rel = displayRelation(row.type, entityType, row.direction);
      const count = (seen.get(rel) ?? 0) + 1;
      seen.set(rel, count);
      const total = totals.get(rel) ?? 0;
      const collapsed = total >= COLLAPSE_THRESHOLD && !expandedGroups.has(rel);
      if (!collapsed || count <= COLLAPSE_PREVIEW) {
        items.push({ kind: 'row', row, rel });
      }
      if (collapsed && count === total) {
        items.push({ kind: 'expand', rel, hidden: total - COLLAPSE_PREVIEW, total });
      }
    }
    return items;
  }, [rows, entityType, expandedGroups]);

  return (
    <>
      <h3 className={styles.sectionTitle}>{title} ({rows.length} matching)</h3>
      <Table>
        <thead>
          <tr>
            <Th>Relation</Th>
            <Th>Entity</Th>
            <Th>Conservative</Th>
          </tr>
        </thead>
        <tbody>
          {grouped.map((entry) => {
            if (entry.kind === 'expand') {
              return (
                <tr key={`expand:${entry.rel}`} className={styles.collapseRow}>
                  <Td colSpan={3}>
                    <Button
                      type="button"
                      size="sm"
                      variant="ghost"
                      onClick={() => setExpandedGroups((prev) => new Set(prev).add(entry.rel))}
                    >
                      Show {entry.hidden} more “{entry.rel}” rows ({entry.total} matching)
                    </Button>
                  </Td>
                </tr>
              );
            }
            const { row, rel } = entry;
            return (
              <tr key={`${row.direction}:${row.type}:${row.entity_id_hex}`}>
                <Td>{rel}</Td>
                <Td>
                  <EntityLink
                    idHex={row.entity_id_hex}
                    label={relationEntityLabel(row, ambiguous)}
                  />
                </Td>
                <Td><ConsensusBadge mu={row.eff_mu} witnesses={row.witnesses} tone="explore" /></Td>
              </tr>
            );
          })}
        </tbody>
      </Table>
    </>
  );
}
