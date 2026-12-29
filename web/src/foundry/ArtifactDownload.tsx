import { useEffect, useRef, useState } from 'react';
import { Button, ErrorText, Muted } from '@ui';
import { apiFetch, laplaceHeaders } from '../api/client';
import { useAppStore } from '../store';

export function ArtifactDownload({ticket,digest,filename,size}:{ticket:string;digest:string;filename:string;size:number}) {
  const pending=useRef<AbortController|null>(null);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const {tenant,authorityRevision}=useAppStore();
  useEffect(()=>()=>pending.current?.abort(),[authorityRevision]);
  async function retrieve() {
    if(pending.current) return;
    const controller=new AbortController();
    pending.current=controller;
    setBusy(true);
    setError('');
    try {
      const response=await apiFetch('/v1/synthesis/download',{method:'POST',credentials:'same-origin',headers:laplaceHeaders({tenant}),
        body:JSON.stringify({ticket}),signal:controller.signal,cache:'no-store'}, 60 * 60_000);
      if(!response.ok) throw new Error(response.status===409?'The artifact changed.':response.status===403?'Export access changed.':
        response.status===404?'The ticket expired or the artifact is unavailable.':'Download failed. Retry the download without exporting again.');
      const blob=await response.blob();
      if(blob.size!==size) throw new Error('Incomplete artifact. Retry the download.');
      if(controller.signal.aborted || authorityRevision!==useAppStore.getState().authorityRevision) return;
      const link=document.createElement('a');
      link.href=URL.createObjectURL(blob);link.download=filename;link.click();
      setTimeout(()=>URL.revokeObjectURL(link.href),60000);
    } catch(e) {
      if(!controller.signal.aborted) setError(e instanceof Error ? e.message : 'Download interrupted.');
    } finally {pending.current=null;setBusy(false)}
  }
  return <>
    <Muted>Server SHA-256 <code>{digest}</code>. Download access lasts up to one hour while the server file remains available.</Muted>
    {busy ? <Button onClick={()=>pending.current?.abort()}>Cancel download</Button>
      : <Button onClick={()=>void retrieve()}>Download checkpoint</Button>}
    {error && <ErrorText role="alert">{error}</ErrorText>}
  </>;
}
