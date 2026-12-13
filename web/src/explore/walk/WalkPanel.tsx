import { useState, useEffect } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Button, ErrorText, Field, Input, Muted, Panel, Stack } from '@ui';
import type { ForwardPassProof, ForwardTraceStep } from '../../api/forwardProof';
import { apiGet, apiPost, PaymentRequiredError, type ApiOptions } from '../../api/client';
import { useAppStore } from '../../store';
import { useExploreStore } from '../store';
import { GatePrompt } from '../components/GatePrompt';
import { relationWords } from '../../domain/Strand/StrandList';
import { ForwardPassProofPanel } from '../../chat/ForwardPassProofPanel';
import { ReviewReceipt } from '../../auth/ReceiptRemoval';
import { SessionReceipts, matchesReceipt } from './ReceiptComparison';
import styles from './WalkPanel.module.css';

export function WalkPanel() {
  const { tenant, quoteId, session, messages, authUser, authorityRevision } = useAppStore();
  const [search] = useSearchParams();
  const requestedTurn = Number(search.get('turn') ?? '-1');
  const exploreQuote = useExploreStore((s) => s.quoteId);
  const setWalkPath = useExploreStore((s) => s.setWalkPath);
  const [prompt, setPrompt] = useState('How does lightning work?');
  const [steps, setSteps] = useState(32);
  const [depth, setDepth] = useState(4);
  const [fanout, setFanout] = useState(8);
  const [topK, setTopK] = useState(10);
  const [trace, setTrace] = useState<ForwardTraceStep[]>([]);
  const [needsQuote, setNeedsQuote] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ran, setRan] = useState(false);

  const chatTurns = messages.flatMap((message, index) => {
    if (message.role !== 'assistant' || !message.forwardProof) return [];
    const promptMsg = [...messages.slice(0, index)].reverse().find((m) => m.role === 'user');
    return [{
      index,
      prompt: promptMsg?.content ?? '',
      response: message.content,
      proof: message.forwardProof,
      performance: message.performance,
    }];
  });

  const quote = exploreQuote || quoteId;

  async function run() {
    if (busy) return;
    setRan(false);
    setTrace([]);
    setWalkPath([]);
    setErr(null);
    setNeedsQuote(false);
    setBusy(true);
    const opts: ApiOptions = { tenant, quoteId: quote };
    try {
      const res = await apiPost<{ trace_origin?:string; trace: ForwardTraceStep[] }>(
        '/v1/explain/report',
        {
          prompt,
          depth,
          beam: fanout,
          academic: false,
          steps,
          max_stride: 5,
          spread: 0,
          top_k: topK,
        },
        opts,
      );
      if (authorityRevision !== useAppStore.getState().authorityRevision) return;
      if (res.trace_origin !== 'postgres_forward_trace' || !Array.isArray(res.trace))
        throw new Error('This server did not identify a PostgreSQL trace. Step metrics are unavailable.');
      const receipts = res.trace;
      setTrace(receipts);
      const emitted = receipts.filter((s) => s.event === 'emit');
      setWalkPath(emitted.filter(s => /^[0-9a-f]{32}$/i.test(s.entity_id_hex)).map((s, i) => ({
        idHex: s.entity_id_hex,
        label: s.entity || `Unrealized selection ${i + 1}`,
      })));
    } catch (e) {
      if (e instanceof PaymentRequiredError) setNeedsQuote(true);
      else setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
      setRan(true);
    }
  }

  // An ordinal alone can point to a different conversation after a switch.
  if (['turn', 'session', 'turn_id', 'response_id'].some(key => search.has(key))) {
    if (['session','turn_id','response_id'].some(k => search.getAll(k).length > 1) || search.has('turn'))
      return <Unavailable />;
    const matches = chatTurns.filter(({ proof }) =>
      proof.witnessed && proof.session && proof.turn_id && proof.response_id &&
      proof.session === search.get('session') && proof.turn_id === search.get('turn_id') &&
      proof.response_id === search.get('response_id'));
    return (
      <Stack>
        <Link to="/chat">Back to chat</Link>
        {matches.length === 1 ? (
          <>
            <p>{matches[0].response}</p>
            <ForwardPassProofPanel proof={matches[0].proof} />
            <ReviewReceipt target={{kind:'turn',session:matches[0].proof.session!,id:matches[0].proof.turn_id!}} />
          </>
        ) : (
          authUser && !search.has('turn') && search.has('session') && matches.length === 0
            ? <StoredReceipts key={JSON.stringify([tenant,authorityRevision,search.toString()])} search={search} />
            : <Unavailable />
        )}
      </Stack>
    );
  }

  const emitted = trace.filter((s) => s.event === 'emit');
  return (
    <Panel title="Reasoning trace">
      <Stack gap={4}>
        {needsQuote && (
          <GatePrompt
            serviceId="explain.trace"
            label="Approve a new, separate PostgreSQL trace. Select Trace to run it."
            onReady={() => setNeedsQuote(false)}
          />
        )}
          <Muted>Trace runs a new PostgreSQL exploration with the limits below. Open a saved chat receipt to inspect the original answer.</Muted>
          <form className={styles.controls} onSubmit={(e) => { e.preventDefault(); void run(); }}>
            <Field label="Prompt" layout="row" htmlFor="walk-prompt">
              <Input id="walk-prompt" value={prompt} onChange={(e) => setPrompt(e.target.value)} />
            </Field>
            <details className={styles.limits}>
              <summary>Limits</summary>
              <div className={styles.controls}>
                <Field label="Max emitted entities" layout="row" htmlFor="walk-steps">
                  <Input id="walk-steps" type="number" min={1} max={256} value={steps} onChange={(e) => setSteps(Number(e.target.value))} />
                </Field>
                <Field label="Hops per choice" layout="row" htmlFor="walk-depth">
                  <Input id="walk-depth" type="number" min={1} max={32} value={depth} onChange={(e) => setDepth(Number(e.target.value))} />
                </Field>
                <Field label="Strands followed per hop" layout="row" htmlFor="walk-fanout">
                  <Input id="walk-fanout" type="number" min={1} max={128} value={fanout} onChange={(e) => setFanout(Number(e.target.value))} />
                </Field>
                <Field label="Candidates compared" layout="row" htmlFor="walk-topk">
                  <Input id="walk-topk" type="number" min={1} max={128} value={topK} onChange={(e) => setTopK(Number(e.target.value))} />
                </Field>
              </div>
            </details>
            <Button type="submit" disabled={busy || !prompt.trim()}>{busy ? 'Tracing…' : 'Trace'}</Button>
          </form>
          {ran && trace.length === 0 && !err && !needsQuote ? (
            <Muted role="status">This exploration returned no route or emission rows.</Muted>
          ) : null}
          {trace.length > 0 ? (
            <>
              <Muted>
                {emitted.length > 0
                  ? `Emitted ${emitted.length} ${emitted.length === 1 ? 'entity' : 'entities'}: ${emitted.map((s) => s.entity || '(unrealised)').join(' ')}`
                  : 'The exploration returned only route rows.'}
              </Muted>
              <ol className={styles.trace}>
                {trace.map((s, i) => (
                  <li key={`${s.step}-${s.routing_round}-${s.event}-${i}`}>
                    <strong>
                      {s.event === 'emit' ? 'Emitted ' : 'Considered '}
                      {s.entity_id_hex && /^[0-9a-f]{32}$/i.test(s.entity_id_hex)
                        ? <Link to={`/explore/entity/${s.entity_id_hex}`}>{s.entity || s.entity_id_hex}</Link>
                        : (s.entity || 'an unrealised entity')}
                    </strong>
                    <span className={styles.detail}>
                      {[
                        `step ${s.step}${s.event === 'route' ? `, hops ${s.routing_round}` : ''}`,
                        `${s.candidate_count.toLocaleString()} ${s.candidate_count === 1 ? 'candidate' : 'candidates'}`,
                        s.support_relation
                          ? `${s.support_outbound === false ? 'reached from' : 'via'} ${relationWords(s.support_relation)}${s.event === 'route' && s.support_anchor ? ` (${s.support_anchor})` : ''}`
                          : s.sequence_occurrences > 0 ? `follows recorded text ${s.sequence_occurrences.toLocaleString()} ${s.sequence_occurrences === 1 ? 'time' : 'times'}` : null,
                        s.support_relation_id_hex ? `${s.support_sources} source records` : null,
                        s.support_rating != null && s.support_rd != null ? `rating ${s.support_rating} · RD ${s.support_rd}` : null,
                      ].filter(Boolean).join(' · ')}
                    </span>
                    <details>
                      <summary>Inspect route and evidence</summary>
                      <p>Ordered context {s.ordered_context_count} · stride {s.stride_used}</p>
                      {s.event === 'emit' && <p>Proposal channels {s.proposal_channel_count} · exact channels {s.exact_channel_count} · sequence occurrences {s.sequence_occurrences} · covered {s.covered_occurrences}</p>}
                      {s.event === 'route' && s.support_anchor_id_hex && <p><Link to={`/explore/entity/${s.support_anchor_id_hex}`}>Route predecessor {s.support_anchor_id_hex}</Link></p>}
                      {s.support_relation_id_hex && <p><Link to={`/explore/entity/${s.support_relation_id_hex}`}>Relation {s.support_relation_id_hex}</Link></p>}
                      <Muted>The trace omits the supporting claim ID, role bindings and exclusion reasons. Candidate counts cannot explain why an alternative was missing.</Muted>
                    </details>
                  </li>
                ))}
              </ol>
            </>
          ) : null}
        </Stack>
      {err ? <ErrorText>{err}</ErrorText> : null}
      {chatTurns.length > 0 ? (
        <Stack gap={3}>
          <h3>Session Chat forward receipts</h3>
          <Muted>Receipts produced by Chat turns in session <code>{session ?? 'active'}</code> (<Link to="/chat">Back to Chat</Link>).</Muted>
          {chatTurns.map((turn, ordinal) => (
            <details key={turn.index} open={requestedTurn === turn.index || (requestedTurn < 0 && ordinal === chatTurns.length - 1)}>
              <summary>
                Turn {ordinal + 1}: {turn.prompt || '(prompt)'} {turn.proof.turn_id ? `· ${turn.proof.turn_id}` : ''}
              </summary>
              <Stack gap={2}>
                <Muted>Response: {turn.response || 'no realized response'}</Muted>
                <ForwardPassProofPanel proof={turn.proof} />
              </Stack>
            </details>
          ))}
        </Stack>
      ) : null}
    </Panel>
  );
}

type Original = {response:string; proof:ForwardPassProof};
type Reference = {turnId:string; responseId:string; recordedAt:string};

function Unavailable() {
  return <p role="status">Original receipt unavailable. No inference was run.</p>;
}

function StoredReceipts({search}: {search:URLSearchParams}) {
  const session = search.get('session') ?? '';
  const turn = search.get('turn_id');
  const response = search.get('response_id');
  const [result,setResult] = useState<Original | Reference[] | null>();
  const [attempt,setAttempt] = useState(0);
  const tenant = useAppStore(s => s.tenant);
  const list = turn == null && response == null;
  const valid = /^[a-z0-9._@-]{1,128}$/i.test(session)
    && ['session','turn_id','response_id'].every(k => search.getAll(k).length <= 1)
    && (list || (/^[a-f0-9]{32}$/i.test(turn ?? '') && /^[a-f0-9]{32}$/i.test(response ?? '')));
  useEffect(() => {
    if (!valid) return;
    const controller = new AbortController();
    const path = '/v1/auth/conversations/receipts' + (list ? '' : `/${turn}/${response}`);
    // A synchronous unmount (including StrictMode) should issue no request.
    queueMicrotask(() => {
      if (controller.signal.aborted) return;
      void apiGet<Original | Reference[]>(path + '?' + new URLSearchParams({session}), {tenant,signal:controller.signal})
      .then(data => {
        if (controller.signal.aborted) return;
        if (Array.isArray(data)) {
          setResult(list && new Set(data.map(r=>r.turnId)).size === data.length && data.every(r => /^[a-f0-9]{32}$/i.test(r.turnId) && /^[a-f0-9]{32}$/i.test(r.responseId)) ? data : null);
          return;
        }
        setResult(!list && matchesReceipt(data,session,turn!,response!) ? data : null);
      }).catch(() => { if (!controller.signal.aborted) setResult(null); });
    });
    return () => controller.abort();
  }, [tenant,valid,session,list,turn,response,attempt]);
  if (!valid) return <Unavailable />;
  if (result === undefined) return <p role="status">Reading saved receipts…</p>;
  if (!result) return <><Unavailable /><Button onClick={() => { setResult(undefined); setAttempt(n => n+1); }}>Retry receipt read</Button></>;
  if (Array.isArray(result)) return <Panel title="Session receipts">
    <SessionReceipts session={session} tenant={tenant} items={result} />
  </Panel>;
  return <>
    <Link to={`/explore/walk?${new URLSearchParams({session})}`}>Session receipts</Link>
    <p style={{whiteSpace:'pre-wrap',overflowWrap:'anywhere'}}>{result.response}</p>
    <ForwardPassProofPanel proof={result.proof} />
    <ReviewReceipt target={{kind:'turn',session,id:turn!}} />
  </>;
}
