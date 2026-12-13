import { useRef, useState } from 'react';
import { apiPost, plainMessage } from '../api/client';
import type { components } from '../api/types.gen';
import type { ExploreStatementPart } from '../explore/types';
import { useAppStore } from '../store';
import { Button, Muted } from '@ui';

type Receipt = components['schemas']['FeedbackResponse'];
function standing(value:Receipt['standing_before']) {
  return value ? `Rating ${value.rating} ± ${value.deviation} RD · ${value.matches} games · confidence ${value.confidence}` : 'Standing unavailable';
}

export function ClaimFeedback({id,parts}:{id:string;parts:ExploreStatementPart[]}) {
  const {tenant,authUser,authorityRevision} = useAppStore();
  const [busy,setBusy] = useState(false);
  const lock = useRef(false);
  const [error,setError] = useState('');
  const [receipt,setReceipt] = useState<Receipt>();
  const roles = ['subject','relation','object'];
  if (!authUser || parts.length !== 3 || parts.some((part,i) =>
    part.role !== roles[i] || part.run !== 1 || !part.label || part.label === part.id)) return null;
  const [subject,relation,object] = parts.map(part => part.label);
  async function send(verdict:string,preview:boolean) {
    if (lock.current || useAppStore.getState().authorityRevision !== authorityRevision) return;
    if (!preview && (receipt?.object !== 'laplace.feedback.preview' || receipt.verdict !== verdict)) return;
    lock.current = true;
    setBusy(true);
    setError('');
    setReceipt(undefined);
    try {
      const data = await apiPost<Receipt>('/v1/feedback',{subject,relation,object,verdict,preview,
        expected_claim_id:id,expected_tenant:tenant,expected_participant:authUser?.id},{tenant});
      if (data.claim_id !== id || data.participant !== authUser?.id || data.verdict !== verdict ||
          data.subject !== subject || data.relation !== relation || data.claim_object !== object ||
          data.object !== (preview ? 'laplace.feedback.preview' : 'laplace.feedback'))
        throw new Error('The receipt did not match this request.');
      setReceipt(data);
    } catch (e) {
      setError((preview ? 'Review unavailable. ' : 'No matching receipt. Check standing before trying again. ') + plainMessage(e));
    } finally {
      setBusy(false);
      lock.current = false;
    }
  }
  return <section aria-label="Claim feedback">
    <Muted>Feedback is a user observation. It cannot create a curated attestation.</Muted>
    {!receipt && <>
      <Button disabled={busy} onClick={() => void send('confirm',true)}>Review confirmation</Button>
      <Button disabled={busy} onClick={() => void send('refute',true)}>Review dispute</Button>
    </>}
    {busy && <p role="status">Waiting for the server…</p>}
    {error && <p role="alert">{error}</p>}
    {receipt && <div role="status">
      <p>{receipt.verdict} · {receipt.claim_id}</p>
      <p>Workspace {tenant} · actor {receipt.participant}</p>
      <p>Subject “{receipt.subject}” · relation “{receipt.relation}” · object “{receipt.claim_object}”</p>
      <p>Before · {standing(receipt.standing_before)}</p>
      {receipt.object === 'laplace.feedback.preview' ? <>
        <Button onClick={() => void send(receipt.verdict,false)}>Submit {receipt.verdict === 'confirm' ? 'confirmation' : 'dispute'}</Button>
        <Button onClick={() => setReceipt(undefined)}>Cancel review</Button>
      </> : <>
        <p>Feedback recorded · witness {receipt.witness_id}</p>
        <p>After · {standing(receipt.standing_after)}</p>
        <Muted>Other events can also change standing between these reads.</Muted>
      </>}
    </div>}
  </section>;
}
