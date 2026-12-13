import { useRef, useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Field, Input, Modal, Muted, Panel, ReadStatus, Select, TextArea, useReadResource } from '@ui';
import { ResultWorkspace, type ResultColumn } from '../ui/composites/ResultWorkspace/ResultWorkspace';
import { captureRows } from '../ui/lib/resultRows';
import { admitContentRaw, listContent, readContent, readContentBytes } from './api';
import { usePlatformAccess } from '../auth/access';
import { admissionScope, useAppStore } from '../store';
import { firstDifference, verifyReadback, supportedReceipt, textBytes, type ContentMode } from './content';
import { type UploadItem } from './uploadQueue';
import { readAdmissionHistory, recordAdmissions, type AdmissionRecord } from './admissionHistory';
import { VerifiedPreview } from './VerifiedPreview';
import { ReviewReceipt } from '../auth/ReceiptRemoval';
import { AuthorityPackages } from './AuthorityPackages';
import { useUploadQueue } from './UploadProvider';
import styles from './DataView.module.css';

type VisibleItem = Omit<UploadItem, 'read' | 'body' | 'receipt'> & { file_id?: string; content_id?: string; source?: string };
export function DataView() {
  const { tenant, authUser } = useAppStore();
  return <DataWorkspace key={JSON.stringify([tenant, authUser?.id])} tenant={tenant} />;
}
function DataWorkspace({ tenant }: { tenant: string }) {
  const { permissions } = usePlatformAccess();
  const { queue, scope } = useUploadQueue();
  const state = useSyncExternalStore(queue.subscribe, queue.getSnapshot, queue.getSnapshot);
  const [params, setParams] = useSearchParams();
  const [mode, setMode] = useState<ContentMode>('text');
  const [name, setName] = useState('');
  const [path, setPath] = useState('');
  const [text, setText] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [retry, setRetry] = useState<VisibleItem | null>(null);
  const requested = params.get('id') ?? '';
  const [lookup, setLookup] = useState(requested);
  useEffect(() => { setLookup(requested); }, [requested]);
  useEffect(() => () => queue.stop(), [queue]);
  function openReceipt(id: string) {
    const next = new URLSearchParams(params); next.set('id', id); setParams(next);
  }
  const rows = useMemo(() => state.items.map(({ read: _read, receipt, ...item }): VisibleItem => ({
    ...item, file_id: receipt?.file_id, content_id: receipt?.content_id, source: receipt?.source,
  })), [state.items]);
  const snapshot = useMemo(() => captureRows(rows, 'Explicit local artifact selection and HTTP admission receipts in this tab. This is not a seed manifest run or a complete source inventory.'), [rows]);
  const [history, setHistory] = useState<AdmissionRecord[]>(() => readAdmissionHistory(scope));
  useEffect(() => { setHistory((current) => recordAdmissions(scope, current, state.items)); }, [scope, state.items]);
  const serverHistory = useReadResource({
    key: JSON.stringify(['user-content-list', scope]),
    read: (signal) => listContent(50, { tenant, signal }),
  });
  const serverIds = new Set(serverHistory.data?.items.map(item => item.file_id.toLowerCase()));
  const combinedHistory = useMemo(() => {
    const byId = new Set(history.map((row) => row.file_id.toLowerCase()));
    const serverOnly = (serverHistory.data?.items ?? [])
      .filter((item) => !byId.has(item.file_id.toLowerCase()))
      .map((item) => ({
        file_id: item.file_id,
        content_id: item.receipt?.content_id ?? '',
        name: item.label || item.file_id.slice(0, 12),
        path: item.receipt?.path ?? '',
        mode: 'text' as ContentMode,
        bytes: item.bytes,
        admitted_at: '',
        tier: item.tier,
        fromServer: true as const,
      }));
    return [
      ...history.map((row) => ({ ...row, tier: undefined as number | undefined, fromServer: false as const })),
      ...serverOnly,
    ];
  }, [history, serverHistory.data]);
  const queued = state.items.filter((item) => item.status === 'queued').length;
  const admitted = state.items.filter((item) => item.status === 'admitted').length;
  const columns: ResultColumn<VisibleItem>[] = [
    { key: 'name', label: 'Artifact' },
    { key: 'path', label: 'Relative path', render: (item) => item.status === 'queued' ? <Input aria-label={`Relative path for ${item.name}`} value={item.path} disabled={state.running} onChange={(event) => queue.edit(item.id, { path: event.target.value, mode: item.mode })} /> : item.path },
    { key: 'mode', label: 'Admission', render: (item) => item.status === 'queued' ? <Select aria-label={`Admission mode for ${item.name}`} value={item.mode} disabled={state.running} onChange={(event) => queue.edit(item.id, { path: item.path, mode: event.target.value as ContentMode })}><option value="text">Text</option><option value="code">Code / structured</option><option value="media">Binary / media</option></Select> : item.mode },
    { key: 'bytes', label: 'Selected bytes' },
    { key: 'status', label: 'Progress', render: (item) => <>{item.status}{item.error && <ErrorText>{item.error}</ErrorText>}</> },
    { key: 'file_id', label: 'Admitted data', render: (item) => item.file_id ? <><Button variant="ghost" size="sm" onClick={() => openReceipt(item.file_id!)}>Read admitted bytes</Button><Link className={styles.receipt} to={`/explore/entity/${item.content_id}`}>Explore content</Link><code className={styles.receipt}>{item.file_id}</code></> : 'No admission receipt' },
    { key: 'id', label: 'Selection controls', render: (item) => <div className={styles.toolbar}>
      {(item.status === 'invalid' || item.status === 'unconfirmed') && <Button variant="ghost" disabled={state.running} onClick={() => item.status === 'unconfirmed' ? setRetry(item) : queue.requeue(item.id)}>Requeue</Button>}
      <Button variant="ghost" disabled={state.running} onClick={() => queue.remove(item.id)}>Remove from selection</Button>
    </div> },
  ];
  return <div className={styles.page}>
    <header><h2>Data workspace</h2><p>Select files or author content, admit through the existing native text/code path, then open the returned records and bytes.</p>
      <Link to="/explore/sources">Browse sources</Link>{permissions.includes('platform.read') && <> · <Link to="/operator?section=ingest">Ingestion runs</Link></>}{' · '}<Link to="/foundry">Foundry &amp; Recipe Studio</Link>{permissions.includes('platform.maintain') && <> · <Link to="/operator?section=ops">Installed operations</Link></>}</header>
    <div className={styles.inputs}>
      <Panel title="Select local files"><div className={styles.stack}>
        <Field label="Admission mode" help="Text accepts valid UTF-8 documents. Code / structured uses the server's registered grammar for each relative path extension. Binary admission accepts raw bytes. Recovery and preview depend on the server reproducing the complete original bytes.">
          <Select value={mode} onChange={(event) => setMode(event.target.value as ContentMode)}><option value="text">Text</option><option value="code">Code / structured source</option><option value="media">Binary / media</option></Select>
        </Field>
        <Field label="Files" help="Selection does not upload anything. Raw bytes (UTF-8 or binary media) are sent only when you start admission.">
          <Input type="file" multiple onChange={(event) => {
            for (const file of Array.from(event.target.files ?? [])) queue.add({ name: file.name, path: file.webkitRelativePath || file.name, mode,
              bytes: file.size,
              body: () => file, read: async () => new Uint8Array(await file.arrayBuffer()) });
            event.target.value = '';
          }} />
        </Field>
        <Muted>Files are streamed by the browser as raw request bodies one at a time—no base64/JSON expansion. No hidden retry, text normalization, repository crawl or seed-manifest execution occurs.</Muted>
      </div></Panel>
      <Panel title="Author an artifact"><form className={styles.stack} onSubmit={(event) => {
        event.preventDefault();
        try {
          const bytes = textBytes(text);
          queue.add({ name, path: path || name, mode, bytes: bytes.length,
            body: () => new Blob([bytes], { type: 'text/plain;charset=utf-8' }), read: async () => bytes }); setError(null);
        } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
      }}>
        <Field label="Artifact name"><Input required value={name} onChange={(event) => setName(event.target.value)} placeholder="notes.md" /></Field>
        <Field label="Relative artifact path" help="Optional; defaults to the artifact name. This is source metadata, not a server filesystem destination."><Input value={path} onChange={(event) => setPath(event.target.value)} placeholder="research/notes.md" /></Field>
        <Field label="Content" help="Whitespace and case are preserved. The selected admission mode also applies to authored content."><TextArea required rows={8} value={text} onChange={(event) => setText(event.target.value)} /></Field>
        <Button type="submit">Add text to selection</Button>{error && <ErrorText role="alert">{error}</ErrorText>}
      </form></Panel>
    </div>
    <Panel title="Selected artifacts" expandable>
      <p>Starting admission sends the selected bytes to this server under tenant <strong>{tenant}</strong>. Removing a selection does not retract or delete admitted data.</p>
      <div className={styles.toolbar}><Button disabled={queued === 0 || state.running} onClick={() => void queue.startRaw((kind, meta, body) => {
          const current = useAppStore.getState();
          if (admissionScope(current) !== scope) throw new Error('The account or tenant changed before submission');
          return admitContentRaw(kind, meta, body, { tenant });
        }).finally(() => void serverHistory.refresh())}>Ingest {queued} queued artifact{queued === 1 ? '' : 's'}</Button>
        <Button variant="ghost" disabled={!state.running || state.stopping} onClick={queue.stop}>{state.stopping ? 'Stopping after current request' : 'Stop after current request'}</Button>
        <span role="status">{admitted} admitted · {queued} queued{state.running ? ' · admission active' : ''}</span></div>
      <Muted>Only the selection present when you press Ingest is submitted. Navigation stops after the current request and retains this selection in memory; reload loses unsubmitted local selections. An unconfirmed request stops the batch without retrying it.</Muted>
      <ResultWorkspace scopeKey={scope} label="Artifact selection" snapshot={snapshot} columns={columns} rowLabel={(item) => item.name} rowKey={(item) => item.id} />
    </Panel>
    <Panel title="Admission history" actions={<Button variant="ghost" size="sm" onClick={() => void serverHistory.refresh()}>Refresh history</Button>}>
      <Muted>Admitted artifacts recorded for tenant <strong>{tenant}</strong> from this tab and up to 50 recent server receipts. Read a file to check current availability.</Muted>
      <ReadStatus label="Server admission history" resource={serverHistory} />
      {combinedHistory.length === 0 ? (serverHistory.status === 'ready' ? <p>No admission receipts returned.</p> : null) : <ul className={styles.history} aria-label="Admission history">
        {combinedHistory.map((row) => <li key={row.file_id}>
          <div className={styles.historyHead}><strong>{row.name}</strong><span className={styles.historyStatus}>{row.fromServer ? 'Server receipt' :
            serverIds.has(row.file_id.toLowerCase()) ? 'Server and tab receipts' : 'Tab receipt'}</span></div>
          <Muted>
            {row.admitted_at ? <><time dateTime={row.admitted_at}>{new Date(row.admitted_at).toLocaleString()}</time>{' · '}</> : row.tier != null ? `tier ${row.tier} · ` : null}
            <code className={styles.receipt}>{row.file_id}</code>{' · '}
            {row.bytes.toLocaleString()} bytes
            {!row.fromServer ? ` · ${row.mode}${row.path && row.path !== row.name ? ` · ${row.path}` : ''}` : ''}
          </Muted>
          <div className={styles.toolbar}>
            <Button variant="ghost" onClick={() => openReceipt(row.file_id)} aria-label={`Read ${row.name}`}>Read</Button>
            {serverIds.has(row.file_id.toLowerCase()) && <ReviewReceipt target={{kind:'file',id:row.file_id}} />}
            {/^[0-9a-f]{32}$/i.test(row.content_id) && <Link to={`/explore/entity/${row.content_id.toLowerCase()}`} aria-label={`Open entity for ${row.name}`}>Open entity</Link>}
            {!row.content_id && /^[0-9a-f]{32}$/i.test(row.file_id) && <Link to={`/explore/entity/${row.file_id.toLowerCase()}`} aria-label={`Explore ${row.name}`}>Explore</Link>}
          </div>
        </li>)}
      </ul>}
    </Panel>
    <Panel title="Open admitted content"><form className={styles.toolbar} onSubmit={(event) => { event.preventDefault(); openReceipt(lookup); }}>
      <Field label="File ID" help="Use a returned ID. Readback uses the current tenant's content endpoint."><Input required pattern="[0-9a-fA-F]{32}" value={lookup} onChange={(event) => setLookup(event.target.value)} /></Field><Button type="submit">Read content</Button>
    </form></Panel>
    {requested && <ContentInspector key={JSON.stringify([scope, requested])} id={requested} tenant={tenant} admission={history.find(row => row.file_id === requested)} />}
    <AuthorityPackages />
    <Modal open={retry != null} onClose={() => setRetry(null)} title="Requeue an unconfirmed admission?" actions={<><Button variant="ghost" onClick={() => setRetry(null)}>Go back</Button><Button onClick={() => { if (retry) queue.requeue(retry.id); setRetry(null); }}>Requeue without starting</Button></>}>
      <p>{retry?.name}: the previous request did not return an admission receipt. It may already have changed server state. Inspect that state before choosing to submit the same artifact again.</p>
    </Modal>
  </div>;
}
function ContentInspector({ id, tenant, admission: local }: { id: string; tenant: string; admission?: AdmissionRecord }) {
  const [error, setError] = useState<string | null>(null);
  const valid = /^[0-9a-f]{32}$/i.test(id);
  const readback = useReadResource({
    key: JSON.stringify(['user-content', tenant, id]), enabled: valid,
    read: (signal) => readContent(id, { tenant, signal }),
  });
  const content = readback.data;
  const admission = local ?? content?.receipt;
  const [downloading, setDownloading] = useState(false);
  const controller = useRef<AbortController | null>(null);
  useEffect(() => () => controller.current?.abort(), [controller]);
  const [preview,setPreview]=useState<ArrayBuffer>();
  async function download(inspect=false) {
    setPreview(undefined);
    if (!content || !admission || downloading) return;
    const request = new AbortController();
    controller.current = request;
    setDownloading(true);
    setError(null);
    try {
      const revision = useAppStore.getState().authorityRevision;
      const bytes = await readContentBytes(id, { tenant, signal: request.signal });
      await verifyReadback(admission, content, bytes);
      if (request.signal.aborted || useAppStore.getState().authorityRevision !== revision) return;
      if(inspect){setPreview(bytes);return}
      const url = URL.createObjectURL(new Blob([bytes], { type: 'application/octet-stream' }));
      // The substrate records a file's name inside its metadata, not as a download name: the file's ID names it.
      const anchor = document.createElement('a'); anchor.href = url; anchor.download = content.file_id;
      document.body.appendChild(anchor); anchor.click(); anchor.remove(); setTimeout(() => URL.revokeObjectURL(url), 1000); setError(null);
    } catch (failure) {
      if (!request.signal.aborted) setError(failure instanceof Error ? failure.message : String(failure));
    } finally { setDownloading(false); }
  }
  return <Panel title="Admitted content readback" expandable actions={<Button variant="ghost" disabled={!valid || downloading || readback.busy} onClick={() => {setPreview(undefined);void readback.refresh()}}>Refresh content</Button>}>
    {!valid ? <ErrorText>This address is not a 32-character hexadecimal ID.</ErrorText> : <ReadStatus label="Admitted content" resource={readback} />}
    {admission && <Muted>Content {admission.content_id} · file decomposition {admission.file_decomposition ?? 'unknown'} · {admission.bytes} bytes at admission</Muted>}
    {readback.error && <p>Original bytes unavailable. No file verification was performed.</p>}
    {content && readback.status === 'ready' && <div className={styles.stack}>
      <h3>File {content.file_id}</h3><Muted>{content.bytes} bytes · stated by {content.source}</Muted>
      <div className={styles.toolbar}>{admission && supportedReceipt(admission)
        ? <><Button disabled={downloading} onClick={() => void download(true)}>Verify and preview bytes</Button><Button disabled={downloading} onClick={() => void download()}>{downloading ? 'Verifying bytes…' : 'Verify bytes and download'}</Button></>
        : <Muted>Verification requires a successful read and a supported receipt.</Muted>}<Link to={`/explore/entity/${content.content_id}`}>Explore content structure</Link><Link to={`/explore/entity/${content.source_id}`}>Inspect source</Link></div>
      {preview && <><VerifiedPreview buffer={preview}/><OriginalComparison recovered={preview} /><Button variant="ghost" onClick={()=>setPreview(undefined)}>Close preview</Button></>}
      {content.text !== null ? <pre className={styles.preview}>{content.text.slice(0, 131072).replace(/[\uD800-\uDBFF]$/, '')}</pre> : <Muted>No text preview was returned. Verification requires a separate raw response.</Muted>}
      {(content.preview_truncated || (content.text && content.text.length > 131072)) && <Muted>Long text preview truncated. Verification uses the complete raw response.</Muted>}
      <details><summary>Identifiers and source context</summary><pre className={styles.preview}>{JSON.stringify({ file_id: content.file_id, content_id: content.content_id, metadata_id: content.metadata_id, source_id: content.source_id, source: content.source }, null, 2)}</pre></details>
    </div>}{error && <ErrorText role="alert">{error}</ErrorText>}
  </Panel>;
}

function OriginalComparison({ recovered }: { recovered: ArrayBuffer }) {
  const current = useRef<AbortController | null>(null);
  const [message, setMessage] = useState('');
  useEffect(() => () => current.current?.abort(), [recovered]);
  async function compare(file: File) {
    current.current?.abort();
    const request = new AbortController();
    current.current = request;
    setMessage('Comparing local bytes…');
    try {
      const difference = await firstDifference(file, recovered, request.signal);
      if (!request.signal.aborted)
        setMessage(difference === null ? `All ${file.size} bytes match the local original.` :
          `Different files. First difference at byte offset ${difference}. Local size ${file.size}, retrieved size ${recovered.byteLength}.`);
    } catch {
      if (!request.signal.aborted) setMessage('Could not finish reading the local file. Select it again.');
    }
  }
  return <><Field label="Compare local original" help="The selected file stays in this browser. Comparison checks every byte against the retrieved copy.">
    <Input type="file" onChange={event => {
      const file = event.target.files?.[0];
      event.target.value = '';
      if (file) void compare(file);
    }} />
  </Field><span role="status">{message}</span></>;
}
