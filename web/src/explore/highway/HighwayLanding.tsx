import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { Muted, Table } from '@ui';
import { exploreHighway } from '../api';
import type { ExploreHighwayDivisionSummary } from '../types';
import { highwayPopulation, relationBands } from '../../query/api';
import type { HighwayPopulationStatus, RelationBand } from '../../query/types';
import { HIGHWAY_LAYERS } from './layers';
import styles from './Highway.module.css';

/**
 * The highway layers as one table, each row linking to its layer page. Consensus volume
 * per row comes from `/v1/query/bands` when band-ranked, and ROM / mask slot counts come
 * from `/v1/explore/highway` (`public.laplace_highway_divisions`).
 */
export function HighwayLanding() {
  const [bands, setBands] = useState<RelationBand[] | null>(null);
  const [divisions, setDivisions] = useState<ExploreHighwayDivisionSummary[] | null>(null);
  const [highway, setHighway] = useState<HighwayPopulationStatus | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [highwayError, setHighwayError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    relationBands({ signal })
      .then((b) => { if (!signal.aborted) setBands(b.bands ?? []); })
      .catch((e) => { if (!signal.aborted) setError(e instanceof Error ? e.message : String(e)); });
    exploreHighway(undefined, undefined, undefined, { signal })
      .then((h) => { if (!signal.aborted) setDivisions(h.divisions ?? []); })
      .catch(() => { if (!signal.aborted) setDivisions([]); });
    highwayPopulation({ signal })
      .then((p) => { if (!signal.aborted) setHighway(p); })
      .catch((e) => { if (!signal.aborted) setHighwayError(e instanceof Error ? e.message : String(e)); });
    return () => controller.abort();
  }, []);

  const bandFor = (band?: number) =>
    band == null ? null : bands?.find((b) => b.band === band) ?? null;
  const divFor = (div?: string) =>
    !div ? null : divisions?.find((d) => d.division.toLowerCase() === div.toLowerCase()) ?? null;
  const sharedBands = new Set(
    HIGHWAY_LAYERS
      .map((l) => l.band)
      .filter((b): b is number => b != null)
      .filter((b, i, arr) => arr.indexOf(b) !== i),
  );

  return (
    <div className={styles.page}>
      <header className={styles.hero}>
        <h2 className={styles.title}>The language highway</h2>
        <p className={styles.lede}>
          One division per layer of the ladder. Each has a roster you can walk, standings ranked by
          witnessed consensus or intrinsic 64-bit highway bank slots, and the exact read that queries it.
        </p>
      </header>

      <section className={styles.population} aria-label="Highway accelerator population">
        <strong>Stored entity-mask accelerator</strong>
        {highwayError ? (
          <span className={styles.err}>status unavailable — {highwayError}</span>
        ) : highway == null ? (
          <span className={styles.empty}>reading live population state…</span>
        ) : (
          <>
            <span>{highway.registry_ready ? 'Registry ready' : 'Registry unavailable'}</span>
            <span>{highway.has_matching_mask == null ? 'Mask check unavailable' :
              highway.has_matching_mask ? 'Found a NOUN or claim mask' : 'No NOUN or claim mask found'}</span>
            <span>Full coverage unknown</span>
            {highway.pending_pairs != null && <span>{highway.pending_pairs.toLocaleString()} pending pairs</span>}
            {highway.pending_refreshes != null && <span>{highway.pending_refreshes.toLocaleString()} pending refreshes</span>}
          </>
        )}
      </section>

      {error && <Muted className={styles.err}>Band volumes unavailable — {error}</Muted>}

      <Table className={styles.standings}>
        <thead>
          <tr>
            <th scope="col">Division</th>
            <th scope="col">Anchors / relations</th>
            <th scope="col" className={styles.num}>Volume</th>
            <th scope="col">Status</th>
          </tr>
        </thead>
        <tbody>
          {HIGHWAY_LAYERS.map((l) => {
            const bandInfo = bandFor(l.band);
            const divInfo = divFor(l.highwayDivision);
            const rows = bandInfo?.consensus_rows ?? null;
            const slots = divInfo?.slot_count ?? null;
            const shared = l.band != null && sharedBands.has(l.band);
            return (
              <tr key={l.slug}>
                <th scope="row" className={styles.divCell}>
                  <Link className={styles.divLink} to={`/explore/highway/${l.slug}`}>{l.name}</Link>
                  <span className={styles.tag}>{l.tag}</span>
                  <span className={styles.blurb}>{l.blurb}</span>
                </th>
                <td className={styles.relCell}>
                  {slots != null
                    ? `${slots.toLocaleString()} ROM ${slots === 1 ? 'anchor' : 'anchors'}`
                    : l.relations.length
                      ? `${l.relations.length} type${l.relations.length === 1 ? '' : 's'}`
                      : '—'}
                </td>
                <td className={styles.num}>
                  {l.band != null
                    ? (error ? '—'
                      : bands == null ? '…'
                      : rows == null ? '—'
                      : shared && bandInfo ? `${rows.toLocaleString()} (${bandInfo.name} band)`
                      : rows.toLocaleString())
                    : slots != null
                      ? `${slots.toLocaleString()} slots`
                      : divisions == null ? '…' : '—'}
                </td>
                <td>
                  {l.band != null ? (
                    error ? <span className={styles.err}>unavailable</span>
                    : bands == null ? <span className={styles.empty}>loading…</span>
                    : rows == null ? <span className={styles.empty}>volume unavailable</span>
                    : rows === 0 ? <span className={styles.empty}>no consensus yet</span>
                    : <span className={styles.live}>live</span>
                  ) : slots != null && slots > 0 ? (
                    <span className={styles.live}>live ROM</span>
                  ) : divisions == null ? (
                    <span className={styles.empty}>loading…</span>
                  ) : (
                    <span className={styles.empty}>empty</span>
                  )}
                </td>
              </tr>
            );
          })}
        </tbody>
      </Table>

      <Muted className={styles.foot}>
        <code>/v1/query/bands</code> reports consensus volume by salience band;{' '}
        <code>/v1/explore/highway</code> inspects the compiled highway ROM divisions and bank slots;{' '}
        <code>/v1/query/highway-status</code> reports the GIN entity-mask index state.
      </Muted>
    </div>
  );
}
