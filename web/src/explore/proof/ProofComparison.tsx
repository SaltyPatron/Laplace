import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { Button, Muted } from '@ui';
import type { StorageProofResponse } from '../types';
import styles from './StorageProofView.module.css';

function summarize(proof: StorageProofResponse) {
  const counts = new Map<string, number>();
  let atoms = 0, deviation = 0;
  for (const node of proof.nodes) {
    counts.set(node.id_hex, (counts.get(node.id_hex) ?? 0) + 1);
    if (node.tier === 0) {
      atoms++;
      deviation = Math.max(deviation, Math.abs(node.radius - 1));
    }
  }
  return {counts, atoms, deviation, root:proof.root_id_hex, rom:proof.perfcache_receipt_hex};
}

// Retain only the explicitly selected identity counts, never the earlier text.
export function ProofComparison({proof}: {proof:StorageProofResponse}) {
  const current = useMemo(() => summarize(proof), [proof]);
  const [before, setBefore] = useState<typeof current | null>(null);
  const [limit,setLimit] = useState(25);
  const groups = useMemo(() => {
    if (!before) return [];
    const ids = [...current.counts.keys()];
    return [
      {label:'Shared', ids:ids.filter(id => before.counts.has(id))},
      {label:'Added', ids:ids.filter(id => !before.counts.has(id))},
      {label:'Removed', ids:[...before.counts.keys()].filter(id => !current.counts.has(id))},
    ];
  }, [before,current]);
  return <section className={styles.section} aria-label="Identity comparison">
    <h3>Identity reuse</h3>
    <p>{proof.nodes.length} emitted occurrences · {current.counts.size} distinct IDs · {current.atoms} Tier 0 occurrences.
      {' '}Maximum |radius − 1| {current.atoms && Number.isFinite(current.deviation) ? current.deviation.toExponential(5) : 'unavailable'}.</p>
    <Muted>Counts describe the emitted structure. Storage savings require a separate measurement.</Muted>
    <div className={styles.formActions}>
      <Button variant="ghost" onClick={() => { setBefore(current); setLimit(25); }}>
        {before ? 'Replace baseline' : 'Use as baseline'}
      </Button>
      {before && <Button variant="ghost" onClick={() => setBefore(null)}>Clear baseline</Button>}
      <Link to="/unicode">Explore the Unicode glome</Link>
    </div>
    {before && <>
      <p>Baseline root <code>{before.root}</code> · {before.root === current.root ? 'Same root' : 'Changed root'}</p>
      {before.rom !== current.rom && <p role="alert">Different Tier 0 ROM receipts. Placement may have changed.</p>}
      {current === before && <p>Edit the text above and compute again to see which IDs changed.</p>}
      {groups.map(group => <details key={group.label}>
        <summary>{group.label} IDs ({group.ids.length})</summary>
        <p>Occurrences before → after</p>
        <ul>{group.ids.slice(0,limit).map(id => <li key={id}>
          <code>{id}</code> {before.counts.get(id) ?? 0} → {current.counts.get(id) ?? 0}
        </li>)}</ul>
        {group.ids.length > limit && <Button variant="ghost" onClick={() => setLimit(n => n+25)}>Show more IDs</Button>}
      </details>)}
    </>}
  </section>;
}
