import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Button, Muted, Panel, ReadStatus, useReadResource } from '@ui';
import { apiGet } from '../api/client';
import type { components } from '../api/types.gen';
import { useAppStore } from '../store';
import styles from './DataView.module.css';

type Inventory = components['schemas']['AuthorityPackageListResponse'];

function packageId(id:string) {
  return /^[a-z0-9][a-z0-9._-]{0,127}$/.test(id) && !/^[a-f0-9]{32}$/.test(id) &&
    !['world','tenant','private','empty','none','deny'].includes(id);
}

export async function inventory(tenant:string, signal:AbortSignal) {
  const result = await apiGet<Inventory>('/v1/authority/packages',{tenant,signal});
  if (result.tenant !== tenant || !Array.isArray(result.packages))
    throw new Error('Package inventory does not match the active workspace.');
  return result;
}

export function AuthorityPackages() {
  const tenant = useAppStore(s => s.tenant);
  const navigate = useNavigate();
  const [open,setOpen] = useState(false);
  const list = useReadResource({
    key: JSON.stringify(['authority-packages', tenant]), enabled:false,
    read:signal => inventory(tenant,signal),
  });
  return <Panel title="Knowledge packages" actions={<Button variant="ghost" disabled={list.busy} onClick={() => {
    setOpen(true);
    void list.refresh();
  }}>{open ? 'Refresh access' : 'Check access'}</Button>}>
    <Muted>Grants apply to this workspace. File receipts belong to the admitting principal. A shared content ID does not establish ownership or permission to read a file.</Muted>
    {open && <ReadStatus resource={list} label="Package inventory" />}
    {open && list.status === 'ready' && list.data && <>
      <p>{list.data.include_all ? 'Operator inventory' : 'Available packages'} · {tenant}</p>
      {!list.data.packages.length && <p>No packages returned for this workspace.</p>}
      <ul className={styles.history}>{list.data.packages.map(item => <li key={item.package_id}>
        <strong>{item.display_name}</strong> <code>{item.package_id}</code>
        <p>{item.visibility} · {item.granted ? 'Access available' : 'No workspace access'} · minimum trust {item.min_trust}
          {' · '}updated <time dateTime={item.updated_at}>{new Date(item.updated_at).toLocaleString()}</time></p>
        {item.granted && packageId(item.package_id) && <>
          <details><summary>Eligible witnesses ({item.witness_ids.length})</summary>
            <ul>{item.witness_ids.map(id => <li key={id}><code className={styles.receipt}>{id}</code></li>)}</ul>
          </details>
          {!!item.witness_ids.length && <Button onClick={() => {
            useAppStore.getState().startPackageChat(item.package_id);
            navigate('/chat');
          }}>Start new chat with {item.display_name}</Button>}
        </>}
      </li>)}</ul>
    </>}
  </Panel>;
}
