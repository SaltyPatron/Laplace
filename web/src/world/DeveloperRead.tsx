import { DeveloperCatalog } from './DeveloperCatalog';
import { useState } from 'react';
import { Link, useSearchParams, useLocation, useNavigate } from 'react-router-dom';
import { Button, Field, Input, Muted, Panel, ReadStatus, Stack, useReadResource } from '@ui';
import { readEntity } from '../data/facets';
import { apiGet } from '../api/client';
import { useAppStore } from '../store';
import type { ExploreEntityPreviewResponse, ExploreResolveResponse } from '../explore/types';
import styles from './DeveloperRead.module.css';

const validId = /^[0-9a-f]{32}$/i;
export default function DeveloperRead() {
  const [params] = useSearchParams();
  const id = params.get('id');
  if (id !== null && !validId.test(id)) return <Panel title="Invalid entity ID">Expected 32 hexadecimal characters.</Panel>;
  return <ReadForm key={id} initial={id ?? 'cumulonimbus'} />;
}

function ReadForm({ initial }: { initial: string }) {
  const tenant = useAppStore(s => s.tenant);
  const {state} = useLocation();
  const navigate = useNavigate();
  const revision = useAppStore(s => s.authorityRevision);
  const [full, setFull] = useState(false);
  const [subject, setSubject] = useState(initial);
  const [notice, setNotice] = useState('');
  const byId = validId.test(subject);
  const path = byId && full ? '/v1/explore/entities/' + subject.toLowerCase()
    : byId ? `/v1/explore/entities/${subject.toLowerCase()}/preview`
    : `/v1/explore/resolve?reference=${encodeURIComponent(subject)}`;
  const result = useReadResource({
    key: JSON.stringify(['developer', path]), enabled: false,
    read: async signal => {
      if (byId && full) return readEntity(subject, {tenant, signal});
      const data = await apiGet<ExploreEntityPreviewResponse | ExploreResolveResponse>(path, { tenant, signal });
      if (!validId.test(data.id_hex) || (byId && data.id_hex.toLowerCase() !== subject.toLowerCase()))
        throw new Error('The response identity does not match the requested subject.');
      return data;
    },
  });
  async function copy() {
    try {
      await navigator.clipboard.writeText('GET ' + path);
      setNotice('Copied the request without credentials.');
    } catch { setNotice('Clipboard unavailable. Select the request above to copy it.'); }
  }
  function download() {
    if (!result.data) return;
    const url = URL.createObjectURL(new Blob([JSON.stringify(result.data, null, 2)], {type:'application/json'}));
    const link = document.createElement('a');
    link.download = `laplace-${result.data.id_hex}.json`;
    link.href = url;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  return <div className={styles.page}><Stack>
    <h1>Developers</h1>
    {state?.subject === initial && state.revision === revision &&
      <Button variant="ghost" onClick={() => navigate(-1)}>Return to subject</Button>}
    <Panel title="Read a subject">
      <form onSubmit={event => { event.preventDefault(); if (subject.trim()) void result.refresh(); }}>
        <Stack>
          <Field label="Reference or entity ID"><Input value={subject} onChange={e => { setSubject(e.target.value); setNotice(''); }} /></Field>
          {byId && <label><input type="checkbox" checked={full} onChange={event => {
            setFull(event.target.checked); setNotice('');
          }} /> Include physicalities and ordered parts</label>}
          <code>GET {path}</code>
          <Muted>Uses your current workspace access. Copied requests include the reference you enter.</Muted>
          <div className={styles.actions}>
            <Button type="submit" disabled={result.busy || !subject.trim()}>Run read</Button>
            <Button type="button" variant="ghost" disabled={!subject.trim()} onClick={copy}>Copy request</Button>
          </div>
          {notice && <span role="status">{notice}</span>}
        </Stack>
      </form>
      <ReadStatus resource={result} label="Subject read" />
    </Panel>
    {result.data && <Panel title={byId && full ? 'Entity record' : byId ? 'Entity preview' : 'Resolved reference'}>
      <div className={styles.actions}>
        <Link to={`/explore/entity/${result.data.id_hex}`}>Inspect {result.data.label}</Link>
        <Button variant="ghost" onClick={download}>Download response JSON</Button>
      </div>
      <pre>{JSON.stringify(result.data, null, 2)}</pre>
    </Panel>}
    <DeveloperCatalog />
  </Stack></div>;
}
