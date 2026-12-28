import { ParentOccurrences } from './ParentOccurrences';
import { Link } from 'react-router-dom';
import { useMemo, useState } from 'react';
import type { Strand, StrandState } from '../../data/contract';
import { relationOf } from '../../data/contract';
import { EntityChip } from '../EntityChip/EntityChip';
import styles from './Strand.module.css';
import { UnstyledButton } from '@ui';

const STATE_LABEL: Record<StrandState, string> = {
  confirmed: 'Confirmed', contested: 'Contested', refuted: 'Refuted', thin: 'Thin evidence', prior: 'Unconfirmed', structural: '',
};
const KIND_LABEL: Record<string, string> = {
  contains: 'Made of', 'contained-in': 'Appears in', precedes: 'Comes before', follows: 'Comes after',
  'co-occurs': 'Occurs with', 'shape-similar': 'Shaped like',
};
/** A relation type the backend returned by ID because it has no recorded name (32 hex digits). */
export const isUnnamedRelation = (relation: string) => /^[0-9a-f]{32}$/i.test(relation.trim());
/** IsA → "is a", AtLocation → "at location", HAS_PART → "has part". An unnamed type reads as such, never as its ID. */
export const relationWords = (relation: string) => isUnnamedRelation(relation)
  ? 'unnamed relation'
  : relation.replace(/([a-z])([A-Z])/g, '$1 $2').replaceAll('_', ' ').toLowerCase();
export const kindLabel = (kind: string) => KIND_LABEL[kind] ?? relationWords(relationOf(kind as Strand['kind']) ?? kind);

/** Consensus as a bar: 0.5 (or 1500 on Glicko scale) is neutral; the bar shows conservative standing. */
export function StandingMeter({ strength, state }: { strength: number | null; state: StrandState }) {
  if (strength == null || state === 'structural') return null;
  const isProb = strength >= 0 && strength <= 1.5;
  const ratio = isProb
    ? Math.max(0, Math.min(1, strength))
    : Math.max(0, Math.min(1, (strength - 800) / (2200 - 800)));
  const title = isProb
    ? `Conservative confidence ${(strength * 100).toFixed(1)}% (neutral 50%)`
    : `Conservative standing ${strength.toFixed(0)} (neutral 1500)`;
  return <span className={styles.meter} data-state={state} title={title}>
    <span className={styles.meterFill} style={{ inlineSize: `${(ratio * 100).toFixed(1)}%` }} />
  </span>;
}

function StrandRow({ strand, side, highlight }: { strand: Strand; side: 'to' | 'from'; highlight?: string }) {
  const other = side === 'to' ? strand.to : strand.from;
  const [open, setOpen] = useState(false);
  const games = strand.spiders.reduce((sum, s) => sum + s.count, 0);
  return <li className={styles.row}>
    <div className={styles.main}>
      <EntityChip id={other.id} label={other.label} highlight={highlight} />
      {strand.paths != null && <span className={styles.muted}>
        {strand.occurrences != null && `${strand.occurrences.toLocaleString()} ${strand.occurrences === 1 ? 'occurrence' : 'occurrences'} · `}
        {strand.paths.toLocaleString()} {strand.paths === 1 ? 'path' : 'paths'}
      </span>}
      {strand.position != null && <span className={styles.muted}>{strand.pathTier != null && <>Tier {strand.pathTier} · </>}Vertex {strand.position}</span>}
      {strand.distances && <span className={styles.muted}>Derived distances · Geodesic {strand.distances.geodesic ?? 'unavailable'} · Fréchet {strand.distances.frechet ?? 'unavailable'}</span>}
      {strand.kind.startsWith('attested:') && !strand.spiders.length && <span className={styles.muted}>Source details unavailable</span>}
      {strand.run && strand.run > 1 && <span className={styles.muted}>× {strand.run}</span>}
      {strand.via && <span className={styles.muted}>{strand.claimId ? 'via' : 'in'} <EntityChip id={strand.via.id} label={strand.via.label} /></span>}
      {strand.claimId && <Link to={`/explore/entity/${strand.claimId}`}>Claim</Link>}
      {strand.bindings?.map((id, index) => <Link key={id} to={`/explore/entity/${id}`}>Binding {index + 1}</Link>)}
    </div>
    <div className={styles.side}>
      {strand.kind === 'contained-in' && strand.spiders[0] && (
        /^[0-9a-f]{32}$/i.test(strand.spiders[0].witness.id)
          ? <EntityChip id={strand.spiders[0].witness.id} label={strand.spiders[0].witness.label} />
          : <span className={styles.muted} data-source={strand.spiders[0].witness.id}>{strand.spiders[0].witness.label || strand.spiders[0].witness.id}</span>
      )}
      {STATE_LABEL[strand.state] && <span className={styles.state} data-state={strand.state}>{STATE_LABEL[strand.state]}</span>}
      <StandingMeter strength={strand.strength} state={strand.state} />
      {strand.kind !== 'contained-in' && strand.spiders.length > 0 && <UnstyledButton type="button" className={styles.witnessButton} aria-expanded={open} onClick={() => setOpen((v) => !v)}>
        {strand.spiders.length} {strand.spiders.length === 1 ? 'source' : 'sources'}{games ? ` · ${games} ${games === 1 ? 'game' : 'games'}` : ''}
      </UnstyledButton>}
    </div>
    {strand.kind === 'contained-in' && <ParentOccurrences child={strand.from.id} parent={strand.to.id} />}
    {open && <ul className={styles.spiders}>{strand.spiders.map((s) => <li key={s.witness.id}>
      <EntityChip id={s.witness.id} label={s.witness.label} />
      <span className={styles.muted}>trust {s.trust} · {s.count} {s.count === 1 ? 'game' : 'games'}{s.score != null ? ` · score ${s.score.toFixed(2)}` : ''}</span>
    </li>)}</ul>}
  </li>;
}

/** Unnamed relation types stay separate groups; the ID is kept for developers in the heading's tooltip. */
function unnamedRelationTitle(strand: Strand | undefined) {
  const relation = strand ? relationOf(strand.kind) : undefined;
  return relation && isUnnamedRelation(relation) ? `Relation type ${relation} has no recorded name` : undefined;
}

const HIGH_REPEAT_THRESHOLD = 6;
const HIGH_REPEAT_PREVIEW = 3;

/** Strands grouped by kind and direction ("dog is a …" vs "… is a dog"), strongest first. One component for every facet. */
export function StrandList({ subjectId, subjectLabel, strands, groupByKind = true, empty }: {
  subjectId: string; subjectLabel?: string; strands: Strand[]; groupByKind?: boolean; empty: string;
}) {
  const subject = subjectId.toLowerCase();
  const [selectedGroup, setSelectedGroup] = useState<string | null>(null);
  const [minSources, setMinSources] = useState(1);
  const [expandedGroups, setExpandedGroups] = useState<Record<string, boolean>>({});

  const hasMultiSource = useMemo(
    () => strands.some((s) => s.spiders.length >= 2),
    [strands],
  );

  const filtered = useMemo(
    () => (minSources <= 1 ? strands : strands.filter((s) => s.spiders.length >= minSources)),
    [strands, minSources],
  );

  const groups = useMemo(() => {
    const map = new Map<string, { title: string; label: string; items: Strand[] }>();
    for (const strand of filtered) {
      const outgoing = strand.from.id === subject;
      const key = groupByKind ? `${strand.kind}|${outgoing ? 'out' : 'in'}` : 'all';
      const words = kindLabel(strand.kind);
      const name = subjectLabel || 'this';
      const title = !groupByKind ? '' : strand.kind.startsWith('attested:') ? (outgoing ? `${name} ${words} …` : `… ${words} ${name}`) : words;
      const label = !groupByKind ? 'all' : `${outgoing ? '→' : '←'} ${words}`;
      const group = map.get(key) ?? { title, label, items: [] };
      group.items.push(strand);
      map.set(key, group);
    }
    return [...map.entries()];
  }, [filtered, groupByKind, subject, subjectLabel]);

  if (!strands.length) return <p className={styles.empty}>{empty}</p>;

  const activeGroup = selectedGroup && groups.some(([k]) => k === selectedGroup) ? selectedGroup : null;
  const visibleGroups = activeGroup ? groups.filter(([k]) => k === activeGroup) : groups;
  const showFilterBar = groupByKind && (groups.length > 1 || hasMultiSource);

  const toggleExpand = (key: string) =>
    setExpandedGroups((prev) => ({ ...prev, [key]: !prev[key] }));

  return <div className={styles.groups}>
    {showFilterBar && (
      <div className={styles.filterBar} role="region" aria-label="Filter recorded relations">
        {groups.length > 1 && (
          <>
            <UnstyledButton
              type="button"
              className={styles.filterPill}
              data-active={activeGroup === null ? 'true' : undefined}
              onClick={() => setSelectedGroup(null)}
            >
              All ({filtered.length})
            </UnstyledButton>
            {groups.map(([key, { label, items }]) => (
              <UnstyledButton
                key={key}
                type="button"
                className={styles.filterPill}
                data-active={activeGroup === key ? 'true' : undefined}
                onClick={() => setSelectedGroup((cur) => (cur === key ? null : key))}
              >
                {label} ({items.length})
              </UnstyledButton>
            ))}
          </>
        )}
        {hasMultiSource && (
          <UnstyledButton
            type="button"
            className={styles.filterPill}
            data-active={minSources >= 2 ? 'true' : undefined}
            onClick={() => setMinSources((v) => (v >= 2 ? 1 : 2))}
            title="Show only claims corroborated by two or more distinct sources"
          >
            2+ sources
          </UnstyledButton>
        )}
      </div>
    )}
    {visibleGroups.length === 0 && (
      <p className={styles.empty}>No relations match the active filter.</p>
    )}
    {visibleGroups.map(([key, { title, items }]) => {
      const collapsible = groupByKind && activeGroup === null && items.length >= HIGH_REPEAT_THRESHOLD;
      const expanded = Boolean(expandedGroups[key]);
      const shown = collapsible && !expanded ? items.slice(0, HIGH_REPEAT_PREVIEW) : items;
      const hiddenCount = items.length - shown.length;
      return <section key={key} className={styles.group} data-relation-group={key}>
        {groupByKind && <h4 className={styles.groupTitle} title={unnamedRelationTitle(items[0])}>{title} <span className={styles.muted}>{items.length}</span></h4>}
        <ul className={styles.list}>{shown.map((strand, index) => <StrandRow key={`${strand.from.id}-${strand.to.id}-${strand.kind}-${index}`} strand={strand}
          side={strand.from.id === subjectId.toLowerCase() ? 'to' : 'from'}
          highlight={strand.kind === 'contained-in' ? subjectLabel : undefined} />)}</ul>
        {collapsible && (
          <div>
            <UnstyledButton type="button" className={styles.witnessButton} onClick={() => toggleExpand(key)}>
              {expanded ? `Show fewer (${HIGH_REPEAT_PREVIEW} of ${items.length})` : `Show ${hiddenCount} more (${items.length} total)`}
            </UnstyledButton>
          </div>
        )}
      </section>;
    })}
  </div>;
}
