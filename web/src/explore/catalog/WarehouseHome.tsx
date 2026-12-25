import { Button, ErrorText, Input, LoadingText, Muted, Panel, ReadStatus, Select, Table, Td, Th, useReadResource } from '@ui';
import { lazy, Suspense } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { exploreCatalog } from '../api';
import { SourceBrowse } from '../browse/SourceBrowse';
import { useAppStore } from '../../store';
import { MasterDetail } from '../../ui/composites/MasterDetail/MasterDetail';
import { FacetCheckboxes } from '../../ui/composites/FacetCheckboxes/FacetCheckboxes';
import { sourceIdentity, sourceInventory } from './sourceInventory';
import styles from './WarehouseHome.module.css';

const EntityDetail = lazy(() => import('../entity/EntityDetail').then(module => ({ default: module.EntityDetail })));

export function WarehouseHome({ embedded = false }: { embedded?: boolean } = {}) {
  const [params, setParams] = useSearchParams();
  const { tenant, quoteId } = useAppStore();
  const catalog = useReadResource({
    key: JSON.stringify(['source-catalog', tenant, quoteId]),
    read: signal => exploreCatalog({ tenant, quoteId, signal }, false, false),
  });
  const sourceQuery = params.get('sources') ?? '';
  const scope = (params.get('scope') ?? 'corpus') as 'corpus' | 'adhoc' | 'system' | 'all';
  const selected = params.get('source');
  const selectedEntity = params.get('entity');
  const stages = params.getAll('stage'), layers = params.getAll('layer'), roles = params.getAll('role');
  const all = catalog.data?.sources ?? [];
  const selectedSource = all.find(source => sourceIdentity(source) === selected);
  const hasKinds = all.some(s => s.witness_kind != null);
  const scopedRows = !hasKinds || scope === 'all'
    ? all
    : all.filter(s => s.witness_kind === scope);
  const subWitnessesByParent = new Map<string, typeof all>();
  for (const row of all) {
    if (row.parent_witness_hex) {
      const list = subWitnessesByParent.get(row.parent_witness_hex) ?? [];
      list.push(row);
      subWitnessesByParent.set(row.parent_witness_hex, list);
    }
  }
  const needle = sourceQuery.trim().toLocaleLowerCase();
  const records = sourceInventory(scopedRows);
  const nameCounts = new Map<string, number>();
  for (const [row] of records) nameCounts.set(row.key, (nameCounts.get(row.key) ?? 0) + 1);
  const matches = (source: (typeof all)[number]) =>
    (!needle || [source.key, source.source_slug, source.id_hex, source.record_id_hex, source.stage, source.layer, source.role].some(value => value?.toLocaleLowerCase().includes(needle))) &&
    (!stages.length || stages.includes(source.stage ?? '')) &&
    (!layers.length || layers.includes(source.layer ?? '')) &&
    (!roles.length || roles.includes(source.role ?? ''));
  const sources = records.filter(group => group.some(matches));
  const siblings = (selectedSource && records.find(group => group.includes(selectedSource))) ?? [];
  const childWitnesses = selectedSource?.id_hex ? (subWitnessesByParent.get(selectedSource.id_hex) ?? []) : [];
  function address(patch: Record<string, string | string[] | null>) {
    const next = new URLSearchParams(params);
    for (const [key, value] of Object.entries(patch)) {
      next.delete(key);
      if (Array.isArray(value)) value.forEach(item => next.append(key, item));
      else if (value !== null && value !== '') next.set(key, value);
    }
    return next;
  }
  const apply = (patch: Record<string, string | string[] | null>, replace = false) => setParams(address(patch), { replace, preventScrollReset: true });
  return <div className={`${styles.home} ${selected || selectedEntity ? styles.hasSelection : ''}`}>
    {!embedded && <header className={styles.hero}>
      <h2>Sources</h2>
      <Muted>Declared corpus sources are shown by default, with multi-witness treebank groups folded under their umbrella source and runtime/session witnesses separated.</Muted>
    </header>}
    <div className={styles.tableTools}>
      <Select value={scope} aria-label="Witness scope" onChange={event => apply({ scope: event.target.value === 'corpus' ? null : event.target.value, stage: null, layer: null })}>
        <option value="corpus">Corpus sources ({all.filter(s => s.witness_kind === 'corpus').length})</option>
        <option value="adhoc">Ad-hoc / unmapped ({all.filter(s => s.witness_kind === 'adhoc').length})</option>
        <option value="system">System &amp; session ({all.filter(s => s.witness_kind === 'system').length})</option>
        <option value="all">All registrations ({all.length})</option>
      </Select>
      <Input value={sourceQuery} onChange={event => apply({ sources: event.target.value }, true)} placeholder="Filter sources…" aria-label="Filter sources" />
      <Button variant="ghost" onClick={() => apply({ sources: null, stage: null, layer: null, role: null })}>Clear filters</Button>
      <Button variant="ghost" disabled={catalog.busy} onClick={() => void catalog.refreshWith(signal => exploreCatalog({tenant, quoteId, signal}, true, false))}>Reload catalogue</Button>
    </div>
    <ReadStatus label="Source catalogue" resource={catalog} />
    {catalog.data && <>
      <div className={styles.facets} role="group" aria-label="Source filters">
        <FacetCheckboxes label="Stage" values={records.map(([source]) => source.stage)} selected={stages} onChange={stage => apply({ stage })} />
        <FacetCheckboxes label="Layer" values={records.map(([source]) => source.layer)} selected={layers} onChange={layer => apply({ layer })} />
      </div>
      <Muted>{sources.length} of {records.length} {scope === 'corpus' ? 'corpus sources' : 'records'} · {all.length} total substrate registrations.
        {catalog.data.captured_at && <> Snapshot taken {new Date(catalog.data.captured_at).toLocaleString()}. Cached for up to five minutes.</>}
        {roles.length > 0 && <> Role filter active. <Button variant="ghost" onClick={() => apply({ role: null })}>Clear role</Button></>}
      </Muted>
      <MasterDetail label="Sources and detail" selected={!!selected || !!selectedEntity} onBack={() => apply({ source: null, entity: null, q: null })}
        master={<Panel title="Source records"><Table><thead><tr><Th>Source</Th><Th>Category / trust</Th><Th>Assertions (approx)</Th><Th>Registrations</Th></tr></thead>
          <tbody>{sources.map(group => {
            const current = selectedSource && group.includes(selectedSource);
            const source = group.find(matches) ?? group[0];
            const totalEvidence = group.reduce((acc, r) => acc + (r.evidence ?? 0), 0);
            const totalSub = group.reduce((acc, r) => acc + (r.sub_witness_count ?? 0), 0);
            return <tr key={source.record_id_hex ?? sourceIdentity(source)} className={current ? styles.selected : undefined} style={{ cursor: 'pointer' }}
              onClick={(event) => {
                if ((event.target as HTMLElement).closest('a,button,input,select')) return;
                apply({ source: sourceIdentity(source), entity: null, q: null });
              }}>
              <Td><Link data-return-key={'registration-' + sourceIdentity(source)} to={`?${address({ source: sourceIdentity(source), entity: null, q: null })}`} aria-current={current ? 'true' : undefined} preventScrollReset>{source.key}</Link>
                {totalSub > 0 && <small className={styles.sourceId}> · +{totalSub.toLocaleString()} sub-witnesses</small>}
                {(nameCounts.get(source.key) ?? 0) > 1 && <small className={styles.sourceId}>{source.record_id_hex ?? source.id_hex}</small>}
              </Td>
              <Td>{source.stage ?? 'Not recorded'}<br />{source.role ?? source.layer ?? 'Not recorded'}</Td>
              <Td>{totalEvidence > 0 ? `~${totalEvidence.toLocaleString()}` : '0'}</Td>
              <Td>{group.length}</Td>
            </tr>;
          })}</tbody></Table>
          {!sources.length && <p>{all.length ? 'No sources match these filters. Clear filters to see the full catalogue.' : 'No registrations were returned.'}</p>}
        </Panel>}>
        {selectedEntity && /^[0-9a-f]{32}$/i.test(selectedEntity) ? <>
          {selected && <Button variant="ghost" onClick={() => apply({ entity: null })}>Back to source</Button>}
          <Suspense fallback={<LoadingText>Reading entity…</LoadingText>}><EntityDetail key={selectedEntity} selectedId={selectedEntity} /></Suspense>
        </> : selected ? <>
          {!selectedSource ? <ErrorText>The selected source is not in this catalogue.</ErrorText> : <>
            {!matches(selectedSource) && <p role="status">The selected source is outside the current filters.</p>}
            {siblings.length > 1 && <label>Registration
              <select className={styles.registrations} value={selected} onChange={event => apply({ source: event.target.value, entity: null, q: null })}>
                {siblings.map(row => <option key={sourceIdentity(row)} value={sourceIdentity(row)}>{sourceIdentity(row)}</option>)}
              </select>
            </label>}
            {childWitnesses.length > 0 && <label>Sub-witnesses ({childWitnesses.length})
              <select className={styles.registrations} value="" onChange={event => { if (event.target.value) apply({ source: event.target.value, entity: null, q: null }); }}>
                <option value="">Inspect a sub-witness…</option>
                {childWitnesses.map(row => <option key={sourceIdentity(row)} value={sourceIdentity(row)}>{row.key} (~{(row.evidence ?? 0).toLocaleString()})</option>)}
              </select>
            </label>}
            <SourceBrowse selectedSource={selectedSource.key} selectedSourceId={selectedSource.id_hex ?? undefined} />
          </>}
        </> : <><h2>Select a source</h2><p>Its identity, metadata and assertions appear here. The source list and filters stay in place.</p></>}
      </MasterDetail>
    </>}
  </div>;
}
