import { useMemo, useState } from 'react';
import { Button, ErrorText, LoadingText, Muted, Panel, Stack, ToggleButton } from '@ui';
import type { ResponseField } from '../../query/types';
import { EntityLink } from '../components/EntityLink';
import styles from './EntityDetail.module.css';

const ISO2_TO_3: Record<string, string> = {
  en: 'eng', fr: 'fra', de: 'deu', es: 'spa', it: 'ita', pt: 'por', nl: 'nld',
  ru: 'rus', zh: 'zho', ja: 'jpn', ko: 'kor', ar: 'ara', pl: 'pol', sv: 'swe',
};

/** Extract an explicit ISO-639 tag when a reading/label carries `[code · ...]` or `[... · code]`. */
function extractTagLang(text: string): string | null {
  const lead = text.match(/^\[\s*([a-z]{2,3})\s*·/);
  if (lead) return ISO2_TO_3[lead[1]] ?? lead[1];
  const trail = text.match(/·\s*(?:language:)?([a-z]{2,3})\s*\]$/);
  if (trail) return ISO2_TO_3[trail[1]] ?? trail[1];
  return null;
}

function preferredBrowserLang(): string {
  const raw = (typeof navigator !== 'undefined' ? navigator.language : '')?.split('-')[0]?.toLowerCase() || '';
  return ISO2_TO_3[raw] ?? raw;
}

export function LexiconEntry({ field, error, onRetry }: {
  field: ResponseField | null;
  error: string | null;
  onRetry: () => void;
}) {
  const [limit, setLimit] = useState(6);
  const [relatedLimit, setRelatedLimit] = useState(8);
  const [selectedLang, setSelectedLang] = useState<string | null>(null);

  const readings = field?.readings ?? [];
  const relationships = field?.connections ?? [];

  const detectedLangs = useMemo(() => {
    const counts = new Map<string, number>();
    for (const r of readings) {
      const code = extractTagLang(r.text);
      if (code) counts.set(code, (counts.get(code) ?? 0) + 1);
    }
    for (const rel of relationships) {
      const code = extractTagLang(rel.to) ?? extractTagLang(rel.from);
      if (code) counts.set(code, (counts.get(code) ?? 0) + 1);
    }
    return [...counts.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  }, [readings, relationships]);

  const prefLang = useMemo(() => preferredBrowserLang(), []);
  // When multiple explicit language tags exist and the user's locale appears among them,
  // offer instant filtering (defaulting to user locale when selectedLang is unset, or 'all').
  const effectiveLang = selectedLang ?? (
    detectedLangs.length > 1 && prefLang && detectedLangs.some(([c]) => c === prefLang) ? prefLang : 'all'
  );

  const visibleReadings = useMemo(() => {
    if (effectiveLang === 'all') return readings;
    const filtered = readings.filter((r) => {
      const code = extractTagLang(r.text);
      return code === null || code === effectiveLang;
    });
    return filtered.length > 0 ? filtered : readings;
  }, [readings, effectiveLang]);

  const visibleRelationships = useMemo(() => {
    if (effectiveLang === 'all') return relationships;
    const filtered = relationships.filter((rel) => {
      const code = extractTagLang(rel.to) ?? extractTagLang(rel.from);
      return code === null || code === effectiveLang;
    });
    return filtered.length > 0 ? filtered : relationships;
  }, [relationships, effectiveLang]);

  if (error) return <Panel title="Meanings and usage"><ErrorText>{error}</ErrorText><Button onClick={onRetry}>Retry</Button></Panel>;
  if (!field) return <Panel title="Meanings and usage"><LoadingText>Reading recorded meanings and usage…</LoadingText></Panel>;

  return <Stack gap={4} className={styles.lexiconEntry}>
    {detectedLangs.length > 1 && (
      <div className={styles.filterPills} role="group" aria-label="Filter readings by language tag">
        <ToggleButton
          className={styles.filterPill}
          pressed={effectiveLang === 'all'}
          onClick={() => setSelectedLang('all')}
        >
          All languages <span className={styles.filterCount}>{readings.length + relationships.length}</span>
        </ToggleButton>
        {detectedLangs.map(([code, count]) => (
          <ToggleButton
            key={code}
            className={styles.filterPill}
            pressed={effectiveLang === code}
            onClick={() => setSelectedLang(code)}
          >
            {code} <span className={styles.filterCount}>{count}</span>
          </ToggleButton>
        ))}
      </div>
    )}
    <Panel title="Meanings and usage">
      {visibleReadings.length === 0 ? <Muted>No recorded description or usage example was found for this entry.</Muted> :
        <ol className={styles.meanings}>{visibleReadings.slice(0, limit).map(reading => <li key={reading.text}>
          <p>{reading.text}</p>
          <details className={styles.sourceEvidence}>
            <summary>Inspect supporting claims</summary>
            {reading.witnesses != null && <p>{reading.witnesses} {reading.witnesses === 1 ? 'witness' : 'witnesses'} recorded for this reading.</p>}
            <ul>{reading.claim_ids.map((id, index) => <li key={id}><EntityLink idHex={id} label={`Recorded claim ${index + 1}`} /></li>)}</ul>
          </details>
        </li>)}</ol>}
      {visibleReadings.length > limit && <Button variant="ghost" onClick={() => setLimit(limit + 6)}>More meanings and usage ({visibleReadings.length - limit})</Button>}
    </Panel>
    {visibleRelationships.length > 0 && <Panel title="Related information">
      <ul className={styles.readableRelations}>{visibleRelationships.slice(0, relatedLimit).map(relationship => {
        return <li key={relationship.claim_id}>
          <p>{relationship.from_id ? <EntityLink idHex={relationship.from_id} label={relationship.from} /> : relationship.from}{' '}
            <span className={styles.relationLabel}>{relationship.relation}</span>{' '}
            {relationship.to_id ? <EntityLink idHex={relationship.to_id} label={relationship.to} /> : relationship.to}</p>
          <details className={styles.sourceEvidence}><summary>Inspect supporting claim</summary>
            <EntityLink idHex={relationship.claim_id} label="Recorded claim" />
          </details>
        </li>;
      })}</ul>
      {visibleRelationships.length > relatedLimit && <Button variant="ghost" onClick={() => setRelatedLimit(relatedLimit + 8)}>More related information ({visibleRelationships.length - relatedLimit})</Button>}
    </Panel>}
  </Stack>;
}
