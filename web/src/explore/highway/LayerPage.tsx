import { useEffect, useState } from 'react';
import { Link, Navigate, useParams } from 'react-router-dom';
import { ErrorText, LoadingText, Muted, Panel, Table } from '@ui';
import { exploreHighway } from '../api';
import type { ExploreHighwayResponse } from '../types';
import { queryLeaders, relationBands } from '../../query/api';
import type { BandLeaders, ClaimLeaderRow, LeaderRow, RelationBand } from '../../query/types';
import { SearchBar } from '../components/SearchBar';
import { findLayer } from './layers';
import { relationWords } from '../../domain/Strand/StrandList';
import styles from './Highway.module.css';

function claimToEdge(c: ClaimLeaderRow): LeaderRow | null {
  if (!c.parts || c.parts.length < 2) return null;
  const subj = c.parts[0];
  const obj = c.parts[c.parts.length - 1];
  const rel = c.parts.length >= 3 ? (c.parts[1].label || c.parts[1].id) : 'member';
  return {
    subject_id: subj.id,
    subject: subj.label || subj.id,
    relation: rel,
    object_id: obj.id,
    object: obj.label || obj.id,
    eff_mu: c.confidence,
    witnesses: c.witnesses,
  };
}

/**
 * One highway layer. Displays rated consensus strands from `/v1/query/leaders` when the layer
 * maps to a salience band, and live highway ROM anchor rosters from `/v1/explore/highway`.
 */
export function LayerPage() {
  const { slug } = useParams();
  const layer = findLayer(slug);

  const [leaders, setLeaders] = useState<BandLeaders[] | null>(null);
  const [band, setBand] = useState<RelationBand | null>(null);
  const [divisionData, setDivisionData] = useState<ExploreHighwayResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  const bandNo = layer?.band;
  const hwDiv = layer?.highwayDivision;

  useEffect(() => {
    let stale = false;
    setLeaders(null);
    setBand(null);
    setDivisionData(null);
    setError(null);

    const tasks: Promise<void>[] = [];
    if (bandNo != null) {
      tasks.push(
        Promise.all([queryLeaders([bandNo], 15), relationBands()])
          .then(([l, b]) => {
            if (stale) return;
            setLeaders(l.bands ?? []);
            setBand(b.bands?.find((x) => x.band === bandNo) ?? null);
          }),
      );
    }
    if (hwDiv) {
      tasks.push(
        exploreHighway(hwDiv, 30, 0)
          .then((res) => { if (!stale) setDivisionData(res); }),
      );
    }

    if (tasks.length > 0) {
      Promise.all(tasks).catch((e) => {
        if (!stale) setError(e instanceof Error ? e.message : String(e));
      });
    }
    return () => { stale = true; };
  }, [bandNo, hwDiv]);

  if (!layer) return <Navigate to="/explore/highway" replace />;

  const directRows = leaders?.[0]?.rows ?? [];
  const claimRows = (leaders?.[0]?.claims ?? []).map(claimToEdge).filter((r): r is LeaderRow => r !== null);
  const rows = directRows.length > 0 ? directRows : claimRows;

  return (
    <div className={styles.page}>
      <header className={styles.hero}>
        <Link className={styles.back} to="/explore/highway">← Highway</Link>
        <h2 className={styles.title}>
          {layer.name} <span className={styles.tag}>{layer.tag}</span>
        </h2>
        <p className={styles.lede}>{layer.blurb}</p>
      </header>

      <div className={styles.grid}>
        <Panel title="Anchors & relations in this division">
          {layer.relations.length > 0 ? (
            <ul className={styles.relList}>
              {layer.relations.map((r) => <li key={r}>{relationWords(r)}</li>)}
            </ul>
          ) : <Muted>This division is read through identifiers rather than named relations.</Muted>}
          <details className={styles.subhead}>
            <summary>For developers: the API read</summary>
            <code className={styles.read}>{layer.read}</code>
          </details>
        </Panel>

        <Panel title="What it contributes">
          <p className={styles.contributes}>{layer.contributes}</p>
          {band && (
            <Muted className={styles.bandNote}>
              {band.consensus_rows.toLocaleString()} rated {band.consensus_rows === 1 ? 'strand' : 'strands'} across{' '}
              {band.relation_types} {band.relation_types === 1 ? 'relation' : 'relations'}.
            </Muted>
          )}
          {divisionData && (
            <Muted className={styles.bandNote}>
              {divisionData.slot_count.toLocaleString()} compiled ROM {divisionData.slot_count === 1 ? 'slot' : 'slots'} in division <code>{hwDiv}</code>.
            </Muted>
          )}
        </Panel>
      </div>

      {bandNo != null && (
        <Panel title="Strongest strands in this division">
          {error ? <ErrorText>{error}</ErrorText>
            : leaders == null ? <LoadingText>Reading the band…</LoadingText>
            : rows.length === 0 ? (
              <Muted>Nothing has been rated in this division yet.</Muted>
            ) : (
              <Table className={styles.standings}>
                <thead>
                  <tr>
                    <th scope="col" className={styles.num}>#</th>
                    <th scope="col">Subject</th>
                    <th scope="col">Relation</th>
                    <th scope="col">Object</th>
                    <th scope="col" className={styles.num}>Confidence</th>
                    <th scope="col" className={styles.num}>Witnesses</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r, i) => {
                    const confVal = Number(r.eff_mu);
                    const confText = confVal <= 1.5 ? `${(confVal * 100).toFixed(1)}%` : confVal.toFixed(0);
                    return (
                      <tr key={`${r.subject_id}-${i}`}>
                        <td className={styles.num}>{i + 1}</td>
                        <td>
                          <Link className={styles.entLink} to={`/explore/entity/${r.subject_id}`}>{r.subject}</Link>
                        </td>
                        <td><span className={styles.rel}>{relationWords(r.relation)}</span></td>
                        <td>
                          <Link className={styles.entLink} to={`/explore/entity/${r.object_id}`}>{r.object}</Link>
                        </td>
                        <td className={styles.num}>{confText}</td>
                        <td className={styles.num}>{r.witnesses.toLocaleString()}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </Table>
            )}
        </Panel>
      )}

      {hwDiv && (
        <Panel title={`Highway ROM anchors (${hwDiv})`}>
          {error && bandNo == null ? <ErrorText>{error}</ErrorText>
            : divisionData == null ? <LoadingText>Reading highway ROM division…</LoadingText>
            : divisionData.members.length === 0 ? (
              <Muted>No slots returned for division {hwDiv}.</Muted>
            ) : (
              <Table className={styles.standings}>
                <thead>
                  <tr>
                    <th scope="col" className={styles.num}>#</th>
                    <th scope="col">Anchor</th>
                    <th scope="col">Address</th>
                    <th scope="col">Admitted</th>
                    <th scope="col" className={styles.num}>Sampled claims</th>
                  </tr>
                </thead>
                <tbody>
                  {divisionData.members.map((m, idx) => (
                    <tr key={m.entity_id_hex}>
                      <td className={styles.num}>{divisionData.offset + idx + 1}</td>
                      <td>
                        <Link className={styles.entLink} to={`/explore/entity/${m.entity_id_hex}`}>
                          {m.entity_label}
                        </Link>
                      </td>
                      <td><code>{m.entity_id_hex.slice(0, 12)}…</code></td>
                      <td>{m.present ? 'witnessed' : 'ROM only'}</td>
                      <td className={styles.num}>{m.claim_count.toLocaleString()}</td>
                    </tr>
                  ))}
                </tbody>
              </Table>
            )}
        </Panel>
      )}

      <Panel title="Enter the division">
        <SearchBar
          placeholder="a word, sense, frame, player, or id hex…"
          label={`Browse a witnessed entity in ${layer.name}`}
          hint="Discovery uses the canonical Browse result set; select the entity you mean, then inspect this division from that identity."
          shortcut={false}
        />
      </Panel>
    </div>
  );
}
