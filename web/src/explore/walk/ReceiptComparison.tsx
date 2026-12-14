import styles from './WalkPanel.module.css';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { Button, Muted, ReadStatus, Table, useReadResource } from '@ui';
import { apiGet } from '../../api/client';
import { limitReason, truncation, type ForwardPassProof } from '../../api/forwardProof';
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
  ['Turn in session', p => p.ordinal],
  ['Earlier turns', p => p.turns_before],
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
  ['Estimated work (µs)', p => p.work?.estimated_us],
  ['Truncated', p => truncation(p.work)],
  ['Limit reached', p => limitReason(p.work)],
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
      <RecordedOutcomes pair={pair} />
      <div className={styles.comparison} role="region" aria-label="Recorded values" tabIndex={0}>
      <Table><thead><tr><th>Recorded value</th>{selected.map(r =>
        <th key={r.turnId}><Link to={receiptLink(session,r)}>{r.turnId}</Link></th>)}</tr></thead>
        <tbody>{metrics.map(([name,read]) => <tr key={name}><th scope="row">{name}</th>
          {pair.map(({proof}) => <td key={proof.turn_id}>{String(read(proof) ?? 'Not recorded')}</td>)}
        </tr>)}</tbody>
      </Table></div>
      <Muted>Work counters alone do not establish reuse of an earlier result.</Muted>
    </>}
  </>;
}

function RecordedOutcomes({pair}: {pair:Original[]}) {
  const [left,right] = pair;
  const bothNative = pair.every(({proof}) => proof.steps_origin === 'native');
  const limit = Math.min(left.proof.steps.length, right.proof.steps.length);
  let first = 0;
  while (bothNative && first < limit) {
    const a = left.proof.steps[first], b = right.proof.steps[first];
    if (a.id !== b.id || a.text !== b.text || a.kind !== b.kind || a.step !== b.step) break;
    first++;
  }
  const sameLength = left.proof.steps.length === right.proof.steps.length;
  return <section aria-label="Recorded outcomes">
    <h3>{left.response === right.response ? 'Same response text' : 'Different response text'}</h3>
    <div className={styles.answers}>
      {pair.map(({proof,response},i) => <article key={proof.turn_id}>
        <h4>Turn {proof.ordinal ?? proof.turn_id?.slice(0,12)} · {proof.firmware || 'Firmware unavailable'}</h4>
        <p dir="auto" className={styles.response}>{response || 'No text emitted'}</p>
        <details>
          <summary>Witness shares · {proof.witness_shares?.length ?? 'Not recorded'}</summary>
          <ul>{proof.witness_shares?.map((share,index) => {
            const id = share.witness_id ?? share.witness;
            const other = pair[1-i].proof.witness_shares;
            const shared = id && other?.some(w => (w.witness_id ?? w.witness) === id);
            return <li key={index}>
              {id ? <Link to={'/explore/entity/'+encodeURIComponent(id)}>{share.label || id}</Link> : share.label || 'Unknown witness'}
              {' · '}{share.share_bp == null ? 'Share unavailable' : share.share_bp+' bp'}
              {' · trust '}{share.trust ?? 'unavailable'}
              {id && other && (shared ? ' · both turns' : ' · this turn only')}
            </li>;
          })}</ul>
        </details>
      </article>)}
    </div>
    {bothNative ? <details>
      <summary>{first === limit && sameLength ? 'Same emission sequence' : 'First emission difference at position '+(first+1)}</summary>
      <Muted>Aligned by emission order. Grounds, continuity and confidence can change even when the text matches.</Muted>
      <StepPairs key={JSON.stringify(pair.map(r=>r.proof.turn_id))} pair={pair} start={first === limit && sameLength ? 0 : first}/>
    </details> : <Muted>Comparing emissions requires recorded native steps on both turns.</Muted>}
  </section>;
}

function StepPairs({pair,start}: {pair:Original[];start:number}) {
  const [index,setIndex] = useState(start);
  const count = Math.max(...pair.map(r => r.proof.steps.length));
  if (!count) return <p>No recorded emissions.</p>;
  return <>
    <div className={styles.controls}>
      <Button disabled={!index} onClick={()=>setIndex(index-1)}>Previous emission</Button>
      <span aria-live="polite">{index+1} of {count}</span>
      <Button disabled={index+1 >= count} onClick={()=>setIndex(index+1)}>Next emission</Button>
    </div>
    <div className={styles.answers}>{pair.map(({proof}) => {
      const step = proof.steps[index];
      return <article key={proof.turn_id}>
        <h4>Turn {proof.ordinal ?? proof.turn_id?.slice(0,12)}</h4>
        {step ? <>
          <p dir="auto" className={styles.response}>{step.text}</p>
          <p>{step.kind} · step {step.step}</p>
          {step.id && <Link to={'/explore/entity/'+encodeURIComponent(step.id)}>{step.id}</Link>}
          <p>Grounds {step.grounds ?? '—'} · continuity {step.continuity ?? '—'} · confidence {step.confidence ?? '—'}</p>
        </> : <p>No emission at this position.</p>}
      </article>;
    })}</div>
  </>;
}
