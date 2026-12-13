import { useEffect } from 'react';
import { useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { WorldLink as RouterLink } from '../../world/WorldLink';
import { changeWorld, selectWorldEntity } from '../../world/context';
import { Button, Panel, ReadStatus, Muted, UnstyledButton, useReadResource } from '@ui';
import { exploreMesh, explorePreview } from '../api';
import { useExploreStore } from '../store';
import { PlayerCard } from '../entity/PlayerCard';
import { MeshLanding } from './MeshLanding';
import { useAppStore } from '../../store';
import type { MeshLink } from './types';
import styles from './MeshView.module.css';

// Legacy belongs_to and roster arrays carry outgoing and incoming claims.
const outgoing = 40;
const incoming = 60;
export function MeshView({ selectedId, embedded = false }: { selectedId?: string; embedded?: boolean } = {}) {
  const { id: routeId } = useParams();
  const id = selectedId ?? routeId;
  if (!id) return <MeshLanding />;
  return <Panel title="Related structure" expandable><MeshDrill key={id} idHex={id} embedded={embedded} /></Panel>;
}

function MeshDrill({ idHex, embedded }: { idHex: string; embedded: boolean }) {
  const nav = useNavigate();
  const location = useLocation();
  const [params, setParams] = useSearchParams();
  const recenter = (id: string) => nav(embedded ? selectWorldEntity(id, location, 'mesh') : `/explore/mesh/${id}`, { preventScrollReset: embedded });
  const { meshTrail, pushMeshCrumb } = useExploreStore();
  const tenant = useAppStore(s => s.tenant);
  const mesh = useReadResource({
    key: JSON.stringify(['mesh', idHex, outgoing, incoming]),
    read: async signal => {
      const result = await exploreMesh(idHex, {tenant, signal}, outgoing, incoming);
      if (result.id.toLowerCase() !== idHex.toLowerCase()) throw new Error('Mesh subject does not match this selection.');
      return result;
    },
  });
  const card = useReadResource({
    key: JSON.stringify(['mesh-preview', idHex]),
    read: async signal => {
      const result = await explorePreview(idHex, {tenant, signal});
      if (result.id_hex.toLowerCase() !== idHex.toLowerCase()) throw new Error('Preview subject does not match this selection.');
      return result;
    },
  });
  const data = mesh.data;
  const preview = card.data;
  useEffect(() => {
    if (data) pushMeshCrumb({ id: data.id, label: data.label || data.id });
  }, [data, pushMeshCrumb]);

  return (
    <div className={`${styles.page} ${embedded ? styles.embedded : ''}`}>
      <nav className={styles.trail} aria-label="Mesh path">
        {!embedded && <RouterLink to="/explore/mesh" className={styles.crumb}>Mesh</RouterLink>}
        {meshTrail.map((c, i) => (
          <span key={c.id} className={styles.crumbWrap}>
            <span className={styles.sep}>›</span>
            {i === meshTrail.length - 1
              ? <span className={styles.crumbCurrent}>{c.label}</span>
              : <RouterLink to={`/explore/mesh/${c.id}`} className={styles.crumb}>{c.label}</RouterLink>}
          </span>
        ))}
      </nav>

      <ReadStatus resource={mesh} label="Mesh" />
      {data && <>
        <Muted>One hop from <code>{data.id}</code>. Each direction has a separate limit. Source attribution is unavailable in this read.</Muted>
          <div className={styles.ladder}>
            <Column
              title="Outgoing claims"
              limit={outgoing}
              links={data.belongs_to}
              side="up"
              onPick={(l) => recenter(l.id)}
              empty="No outgoing claims were returned."
            />

            <div className={styles.node}>
              {data.hub_type && <span className={styles.hubType}>{data.hub_type.replace(/_/g, ' ')}</span>}
              <span className={styles.nodeLabel}>{data.label || data.id}</span>
              <ReadStatus resource={card} label="Standing preview" />
              {preview && (preview.exists ? <PlayerCard preview={preview} /> : <Muted>No recorded subject in this preview.</Muted>)}
              <div className={styles.nodeLinks}>
                <RouterLink to={`/explore/entity/${data.id}`} className={styles.openEntity}>
                  Inspect entity →
                </RouterLink>
                <RouterLink to={`/explore/entity/${data.id}?lens=means`} className={styles.openEntity}>Check evidence</RouterLink>
                {embedded ? <Button variant="ghost" onClick={() => setParams(changeWorld(params, { presentation: 'comparison' }), { preventScrollReset: true })}>Compare →</Button> : <RouterLink
                  to={`/explore/matchup?x=${encodeURIComponent(data.id)}`}
                  className={styles.openEntity}
                >
                  head-to-head →
                </RouterLink>}
              </div>
            </div>

            <Column
              title="Incoming claims"
              limit={incoming}
              links={data.roster}
              side="down"
              onPick={(l) => recenter(l.id)}
              empty="No incoming claims were returned."
            />
          </div>
      </>}
    </div>
  );
}

function Column({ title, limit, links, side, onPick, empty }: {
  title: string; limit: number; links: MeshLink[]; side: 'up' | 'down';
  onPick: (l: MeshLink) => void; empty: string;
}) {
  return (
    <div className={styles.col}>
      <div className={styles.colHead}>
        <span className={styles.colTitle}>{title}</span>
        <Muted className={styles.colHint}>{links.length} returned · limit {limit}{links.length >= limit ? ' · more may exist' : ''}</Muted>
      </div>
      {links.length === 0 ? (
        <Muted className={styles.colEmpty}>{empty}</Muted>
      ) : (
        <ul className={styles.links}>
          {links.map((l, i) => (
            <li key={`${l.id}-${i}`}>
              <UnstyledButton type="button" data-entity-ref={l.id} className={styles.link} onClick={() => onPick(l)}>
                <span className={styles.arrow} aria-hidden="true">{side === 'up' ? '→' : '←'}</span>
                <span className={styles.linkBody}>
                  <small>{side === 'up' ? 'To' : 'From'}</small>
                  <span className={styles.rel}>{l.relation.replace(/_/g, ' ')}</span>
                  <span className={styles.linkLabel}>{l.label || l.id}</span>
                </span>
                {l.hub_type && <span className={styles.linkHub}>{l.hub_type.replace(/_/g, ' ')}</span>}
              </UnstyledButton>
              <RouterLink className={styles.openEntity} to={`/explore/entity/${l.id}`} aria-label={`Inspect ${l.label || l.id} · ${l.id}`}>Inspect</RouterLink>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
