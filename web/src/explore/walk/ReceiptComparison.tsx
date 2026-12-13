import { useState } from 'react';
import { Link } from 'react-router-dom';
import { Button, Muted, ReadStatus, Table, useReadResource } from '@ui';
import { apiGet } from '../../api/client';
import type { ForwardPassProof } from '../../api/forwardProof';
import { formatScope } from '../../chat/ForwardPassProofPanel';

type Reference = {turnId:string; responseId:string; recordedAt:string};
type Original = {response:string; proof:ForwardPassProof};

export function receiptLink(session:string, ref:Reference) {
  return '/explore/walk?' + new URLSearchParams({session,turn_id:ref.turnId,response_id:ref.responseId});
}

export function matchesReceipt(data:Original, session:string, turn:string, response:string) {
  const proof = data?.proof;
  return proof?.witnessed === true && proof.session === session && proof.turn_id === turn &&
    proof.response_id === response && Array.isArray(proof.steps) && typeof data.response === 'string';
}

const metrics: [string, (p:ForwardPassProof) => unknown][] = [
  ['Prompt ID', p => p.prompt_id],
  ['Response ID', p => p.response_id],
  ['Firmware', p => p.firmware],
  ['Firmware ID', p => p.firmware_id],
  ['Program ID', p => p.program_id],
  ['Authority', p => formatScope(p.authority_scope)],
  ['Envelope', p => p.work?.preset ?? p.envelope],
  ['Disposition', p => p.disposition],
  ['Decision ID', p => p.decision_id],
  ['Top salience', p => p.top_salience],
  ['Mean confidence', p => p.mean_confidence],
  ['OODA rounds', p => p.ooda?.rounds_run ?? p.ooda_rounds_run],
  ['Verified', p => p.ooda?.verified ?? p.ooda_verified],
  ['Unverified', p => p.ooda?.unverified ?? p.ooda_unverified],
  ['Native steps', p => p.steps_origin === 'native' ? p.steps.length : undefined],
  ['Wall time (µs)', p => p.work?.wall_us ?? p.wall_us],
  ['Database probes', p => p.work?.db_probes ?? p.db_probes],
  ['Rows scanned', p => p.work?.rows_scanned],
  ['Allocated bytes', p => p.work?.bytes_alloc],
  ['Hops', p => p.work?.hops],
  ['Trajectory tokens', p => p.work?.tokens_out],
];

export function SessionReceipts({session, tenant, items}: {session:string; tenant:string; items:Reference[]}) {
  const [selected,setSelected] = useState<Reference[]>([]);
  const comparison = useReadResource({
    key:JSON.stringify(['receipt-comparison',tenant,session,selected]),enabled:false,
    read:signal => Promise.all(selected.map(async ref => {
      const item = await apiGet<Original>('/v1/auth/conversations/receipts/' + ref.turnId + '/' +
        ref.responseId + '?' + new URLSearchParams({session}), {tenant,signal});
      if (!matchesReceipt(item,session,ref.turnId,ref.responseId)) throw new Error('Original receipt unavailable.');
      return item;
    })),
  });
  const pair = comparison.status === 'ready' && comparison.data?.length === 2 ? comparison.data : null;
  return <>
    <Muted>Up to 50 recent receipts for this conversation. Opening or comparing receipts never runs a prompt.</Muted>
    {!items.length ? <p>No saved receipts were returned for this session.</p> : <ol>{items.map(r =>
      <li key={r.turnId}>
        <input type="checkbox" aria-label={'Compare turn ' + r.turnId} checked={selected.includes(r)}
          disabled={comparison.busy || (selected.length === 2 && !selected.includes(r))}
          onChange={event => setSelected(event.target.checked ? [...selected,r] : selected.filter(item => item !== r))} />
        <Link to={receiptLink(session,r)}>{new Date(r.recordedAt).toLocaleString()} · {r.turnId.slice(0,12)}</Link>
      </li>)}</ol>}
    {items.length >= 2 && <Button disabled={selected.length !== 2 || comparison.busy} onClick={() => void comparison.refresh()}>Compare saved turns</Button>}
    <ReadStatus label="Turn comparison" resource={comparison}/>
    {pair && <>
      <p>{pair[0].proof.prompt_id && pair[0].proof.prompt_id === pair[1].proof.prompt_id
        ? 'Same prompt ID' : 'Prompt IDs differ or are unavailable'} · prior session context may differ.</p>
      <Table><thead><tr><th>Recorded value</th>{selected.map(r =>
        <th key={r.turnId}><Link to={receiptLink(session,r)}>{r.turnId}</Link></th>)}</tr></thead>
        <tbody>{metrics.map(([name,read]) => <tr key={name}><th scope="row">{name}</th>
          {pair.map(({proof}) => <td key={proof.turn_id}>{String(read(proof) ?? 'Not recorded')}</td>)}
        </tr>)}</tbody>
      </Table>
      <Muted>Work counters alone do not establish reuse of an earlier result.</Muted>
    </>}
  </>;
}
