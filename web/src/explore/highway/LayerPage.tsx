import { Link, Navigate, useParams, useSearchParams } from 'react-router-dom';
import { Button, Muted, Panel, ReadStatus, Table, useReadResource } from '@ui';
import { exploreHighway } from '../api';
import { queryLeaders, relationBands } from '../../query/api';
import type { ClaimLeaderRow, LeaderRow } from '../../query/types';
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

  const [params, setParams] = useSearchParams();
  const bandNo = layer?.band;
  const hwDiv = layer?.highwayDivision;
  const offset = Number(params.get('offset') ?? 0);
  const size = 30;
  const validOffset = Number.isSafeInteger(offset) && offset >= 0 && offset <= 2147483647;
  const moveTo = (start: number) => {
    const next = new URLSearchParams(params);
    if (start === 0) next.delete('offset');
    else next.set('offset', String(start));
    setParams(next, { preventScrollReset: true });
  };
  const leaders = useReadResource({
    key: JSON.stringify(['layer-leaders', bandNo]), enabled: bandNo != null,
    read: signal => queryLeaders([bandNo!], 15, { signal }),
  });
  const bands = useReadResource({
    key: 'layer-bands', enabled: bandNo != null,
    read: signal => relationBands({ signal }),
  });
  const band = bands.data?.bands?.find(item => item.band === bandNo);
  const anchors = useReadResource({
    key: JSON.stringify(['layer-anchors', hwDiv, offset]), enabled: !!hwDiv && validOffset,
    read: async signal => {
      const result = await exploreHighway(hwDiv, size, offset, { signal });
      if (result.offset !== offset || result.division !== hwDiv)
        throw new Error('The returned anchors do not match the requested division and offset.');
      return result;
    },
  });
  const divisionData = anchors.data;
  const count = divisionData?.members.length ?? 0;
  const total = divisionData?.slot_count ?? 0;
  const end = offset + count;

  if (!layer) return <Navigate to="/explore/highway" replace />;

  const directRows = leaders.data?.bands?.[0]?.rows ?? [];
  const claimRows = (leaders.data?.bands?.[0]?.claims ?? []).map(claimToEdge).filter((r): r is LeaderRow => r !== null);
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
          {bandNo != null && <ReadStatus label="Division totals" resource={bands} />}
          {band && (
            <Muted className={styles.bandNote}>
              {band.consensus_rows.toLocaleString()} rated {band.consensus_rows === 1 ? 'strand' : 'strands'} across{' '}
              {band.relation_types} {band.relation_types === 1 ? 'relation' : 'relations'}.
            </Muted>
          )}
          {divisionData && (count > 0 || offset === 0) && (
            <Muted className={styles.bandNote}>
              {divisionData.slot_count.toLocaleString()} compiled ROM {divisionData.slot_count === 1 ? 'slot' : 'slots'} in division <code>{hwDiv}</code>.
            </Muted>
          )}
        </Panel>
      </div>

      {bandNo != null && (
        <Panel title="Strongest strands in this division">
          <ReadStatus label="Strongest strands" resource={leaders} />
          {leaders.data && (rows.length === 0 ? (
              <Muted>No strands returned for this band.</Muted>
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
            ))}
        </Panel>
      )}

      {hwDiv && (
        <Panel title={`Highway ROM anchors (${hwDiv})`} expandable label="Highway anchors">
          {!validOffset ? <Muted>Invalid slot offset.</Muted> : <ReadStatus label="Highway anchors" resource={anchors} />}
          <nav aria-label="Anchor pages" className={styles.population}>
            <Button size="sm" variant="ghost" disabled={offset === 0} onClick={() => moveTo(0)}>First</Button>
            <Button size="sm" variant="ghost" disabled={!validOffset || offset === 0}
              onClick={() => moveTo(Math.max(0, offset - size))}>Previous</Button>
            <span aria-live="polite">{count ? `Slots ${(offset + 1).toLocaleString()}–${end.toLocaleString()} of ${total.toLocaleString()}` :
              divisionData && (offset ? 'No slots at this offset. Return to the first page.' : 'No slots returned.')}</span>
            <Button size="sm" variant="ghost" disabled={!count || end >= total} onClick={() => moveTo(end)}>Next</Button>
            <Button size="sm" variant="ghost" disabled={!count || end >= total}
              onClick={() => moveTo(Math.floor((total - 1) / size) * size)}>Last</Button>
          </nav>
          {divisionData && count > 0 && (
            <div className={styles.roster} role="region" tabIndex={0} aria-label="Compiled slots">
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
                      <td>{m.present ? 'In substrate' : 'ROM only'}</td>
                      <td className={styles.num}>{m.claim_count.toLocaleString()}</td>
                    </tr>
                  ))}
                </tbody>
              </Table>
            </div>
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
