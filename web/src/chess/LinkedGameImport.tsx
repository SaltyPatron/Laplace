import { useEffect, useRef, useState } from 'react';
import { Button, ErrorText, Input, Muted, ReadStatus, useReadResource } from '@ui';
import { apiGet, apiPost } from '../api/client';
import { useAccess } from '../auth/access';
import { useAppStore } from '../store';
import type { LabJob, LinkedAccount } from './lab/sse';
import styles from './LinkedGameImport.module.css';

export const siteName = (site: LinkedAccount['site']) => site === 'lichess' ? 'Lichess' : 'Chess.com';
const running = (job: LabJob) => job.state === 'Running' || job.state === 'Pending';
const accountKey = ({site,user}: LinkedAccount) => site + ':' + user;

// One read per authorized view. The same list restores active imports after returning to a player.
export function useImportJobs(enabled: boolean) {
  const {tenant} = useAppStore();
  return useReadResource({
    key: JSON.stringify(['chess-import-jobs',tenant]), enabled,
    read: signal => apiGet<LabJob[]>('/chess/lab/jobs', {tenant,signal}),
  });
}

interface ImportProps {
  fideId: string;
  accounts: LinkedAccount[];
  jobs: ReturnType<typeof useImportJobs>;
  preferredSite?: string;
  initialLimit?: number | null;
  onComplete?: () => void;
}

export function LinkedGameImport({fideId,accounts,jobs,preferredSite,initialLimit,onComplete}: ImportProps) {
  const access = useAccess();
  const allowed = !access.error && access.data?.platform.permissions.includes('ingestion.manage');
  const [limit,setLimit] = useState(initialLimit?.toString() ?? '');
  const [all,setAll] = useState(initialLimit == null);
  const [pending,setPending] = useState(false);
  const [failure,setFailure] = useState('');
  const [started,setStarted] = useState<string>();
  const dispatching = useRef(false);
  const completed = useRef<string | null>(null);
  const active = jobs.data?.find(j => running(j) && j.kind === 'PlayerGamesFetch'
    && j.config?.ingest !== 'false' && accounts.some(a => a.site === j.config?.site
      && a.user.toLowerCase() === j.config.user?.trim().toLowerCase()));
  const jobId = active?.id ?? started;
  const [terminal,setTerminal] = useState<string>();
  const job = useReadResource({
    key: JSON.stringify(['linked-archive',jobId]), enabled: !!allowed && !!jobId && terminal !== jobId,
    refreshMs: 2500,
    read: signal => apiGet<LabJob>('/chess/lab/jobs/' + encodeURIComponent(jobId!),{signal}),
  });
  const result = job.data;
  useEffect(() => {
    if (!result || running(result) || result.id === completed.current) return;
    completed.current = result.id;
    setTerminal(result.id);
    setStarted(result.id);
    void jobs.refresh();
    if (result.state === 'Completed') onComplete?.();
  },[result, jobs.refresh, onComplete]);
  const invalid = !all && (!Number.isSafeInteger(Number(limit)) || Number(limit) < 1 || Number(limit) > 2147483647);
  const busy = pending || !!active || (!!jobId && terminal !== jobId);
  const available = accounts.filter(a => !preferredSite || preferredSite === 'auto' || a.site === preferredSite);

  async function start(account: LinkedAccount) {
    if (dispatching.current || !allowed || account.conflict || invalid || busy || !jobs.data || jobs.error) return;
    dispatching.current = true;
    setPending(true);
    setFailure('');
    try {
      const config = { site:account.site, user:account.user, fideId, linkedOnly:'true', ingest:'true',
        all:String(all), ...(!all && { max:String(Number(limit)) }) };
      const {jobId:id} = await apiPost<{jobId:string}>('/chess/lab/start', {kind:'player-games-fetch',config});
      if (!id) throw new Error('The service did not return a job ID. Check the job list before retrying.');
      setStarted(id);
      setTerminal(undefined);
      void jobs.refresh();
    } catch (error) {
      setFailure(error instanceof Error ? error.message : String(error));
    } finally {
      setPending(false);
      dispatching.current = false;
    }
  }

  if (!available.length) return <Muted>{accounts.length ? 'No linked account for this provider.' : 'No online account linked.'}</Muted>;
  if (!allowed) return <Muted>Import requires ingestion management access.</Muted>;
  return <div className={styles.imports}>
    <Muted>Writes games for FIDE {fideId}. Existing identity links stay unchanged.</Muted>
    <div className={styles.scope}>
      <label><input type="checkbox" checked={all} disabled={busy} onChange={e=>setAll(e.target.checked)} /> Full available archive</label>
      {!all && <label>Game limit <Input aria-label="Linked game limit" type="number" min={1} step={1}
        value={limit} disabled={busy} onChange={e=>setLimit(e.target.value)} /></label>}
    </div>
    {invalid && <ErrorText>Enter a positive whole number up to 2,147,483,647.</ErrorText>}
    {available.map(a => a.conflict
      ? <ErrorText key={accountKey(a)}>{siteName(a.site)} · {a.user} has competing FIDE identities. Review the link.</ErrorText>
      : <Button key={accountKey(a)} size="sm" variant="ghost" onClick={()=>void start(a)}
          disabled={invalid || busy || !jobs.data || !!jobs.error}>
          Import games · {siteName(a.site)} · {a.user} · {all ? 'full archive' : invalid ? 'limit required' : 'up to '+limit}
        </Button>)}
    {failure && <ErrorText role="alert">{failure}</ErrorText>}
    {jobId && <ReadStatus label="Import progress" resource={job}/>}
    {pending && <Muted role="status">Submitting import…</Muted>}
    {result && <div role="status">{result.config?.user} · {result.state} {result.summary.message ?? ''}</div>}
  </div>;
}
