import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAppStore, type ReceiptTarget } from '../store';
import { Button, ErrorText, Input, Panel, Select } from '@ui';
import { apiPost } from '../api/client';
import { forgetAdmission } from '../data/admissionHistory';
import { useUploadQueue } from '../data/UploadProvider';

export function ReviewReceipt({ target }: { target: ReceiptTarget }) {
  const navigate = useNavigate();
  const user = useAppStore(state => state.authUser);
  if (!user) return null;
  return <Button variant="ghost" onClick={() => {
    useAppStore.setState({ receiptTarget: target });
    navigate('/settings?section=security');
  }}>Review receipt removal</Button>;
}

interface Receipt { kind: string; id: string; recordedAt: string; version: string | null; removed: boolean }

export function ReceiptRemoval({ tenantId, userId }: { tenantId: string; userId: string }) {
  const { scope, queue } = useUploadQueue();
  const [target] = useState(() => useAppStore.getState().receiptTarget);
  useEffect(() => { useAppStore.setState({receiptTarget: null}); }, []);
  const [kind, setKind] = useState<string>(target?.kind ?? 'file');
  const [id, setId] = useState(target?.id ?? '');
  const [session, setSession] = useState(target?.kind === 'turn' ? target.session : '');
  const [review, setReview] = useState<Receipt | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState('');
  async function submit() {
    const remove = !!review;
    setBusy(true);
    setError('');
    setResult('');
    try {
      const receipt = await apiPost<Receipt>('/v1/account/receipts/' + (remove ? 'remove' : 'review'), {
        tenantId, userId, kind, id: id.trim(), session: kind === 'turn' ? session.trim() : null, version: review?.version,
      });
      if (receipt.id !== id.trim().toLowerCase() || receipt.kind !== kind || receipt.removed !== remove || (!remove && !receipt.version))
        throw new Error('Unable to confirm this receipt. Review the current record.');
      if (!remove) { setReview(receipt); return; }
      if (kind === 'turn') {
        useAppStore.setState(state => state.tenant === tenantId && state.authUser?.id === userId ? {
          messages: state.messages.map(message =>
            message.forwardProof?.session === session.trim() && message.forwardProof.turn_id === receipt.id
              ? { ...message, forwardProof: undefined } : message),
        } : state);
      }
      let cleared = true;
      if (kind === 'file') {
        for (const item of queue.getSnapshot().items)
          if (item.receipt?.file_id === receipt.id) queue.remove(item.id);
        cleared = forgetAdmission(scope, receipt.id);
      }
      setReview(null);
      setResult('Removed your ' + kind + ' receipt ' + receipt.id + ' from ' + tenantId + '.' +
        (cleared ? '' : ' Browser history could not be updated.'));
      setId('');
      setSession('');
    } catch (err) {
      setReview(null);
      setError(err instanceof Error ? err.message : 'Review the current record before retrying.');
    } finally { setBusy(false); }
  }

  return <Panel title="Remove a private receipt">
    <p>This permanently removes one saved receipt from your account in <strong>{tenantId}</strong>.
      You lose the ability to reopen that copy. Shared content, associations, observations, billing records,
      conversation text, backups, exports and copies in other tabs may remain.</p>
    {review ? <>
      <p>Remove the {kind} receipt <code>{review.id}</code> recorded {new Date(review.recordedAt).toLocaleString()}?</p>
      <Button variant="ghost" disabled={busy} onClick={() => setReview(null)}>Cancel</Button>
    </> : <>
      <label>Receipt type <Select disabled={busy} value={kind} onChange={event => { setKind(event.target.value); setId(''); }}>
        <option value="file">File admission</option><option value="turn">Chat turn</option>
      </Select></label>
      {kind === 'turn' && <label>Conversation session <Input disabled={busy} value={session} onChange={event => setSession(event.target.value)} /></label>}
      <label>{kind === 'turn' ? 'Turn' : 'File'} ID <Input disabled={busy} value={id} onChange={event => setId(event.target.value)} /></label>
    </>}
    <Button disabled={busy || !/^[a-f0-9]{32}$/i.test(id.trim()) || (kind === 'turn' && !session.trim())}
      onClick={() => void submit()}>{review ? 'Permanently remove receipt' : 'Review receipt'}</Button>
    {error && <ErrorText>{error}</ErrorText>}
    {result && <p role="status">{result}</p>}
  </Panel>;
}
