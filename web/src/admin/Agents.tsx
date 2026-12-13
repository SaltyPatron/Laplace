import { useCallback, useEffect, useState } from 'react';
import {
  Badge, Banner, Button, ErrorText, Input, LoadingText, Muted, Panel, Table, TextArea,
} from '@ui';
import { useAppStore } from '../store';
import {
  agentConfig, agentRoutes, askAgent, reviewAgent, type AgentReview, saveAgentConfig,
  type AgentReply, type AgentRoutes,
} from './api';
import styles from './Admin.module.css';

/**
 * External agent routes: the providers the `ask` operation calls out to. Shows each
 * route, whether its credential resolves now, the editable agents.json, and a live
 * ask that proves a route end to end — a misconfigured route otherwise fails the
 * same way as an absent one.
 *
 * Credential values are never fetched: the server sends the variable name a key is
 * read from and a resolved flag. The agents.json parser refuses an inline api_key,
 * since that file ships in the deploy payload.
 */
export function Agents() {
  const { tenant } = useAppStore();
  const [routes, setRoutes] = useState<AgentRoutes | null>(null);
  const [err, setErr] = useState<string | null>(null);

  const [config, setConfig] = useState<string>('');
  const [configPath, setConfigPath] = useState<string | null>(null);
  const [configDirty, setConfigDirty] = useState(false);
  const [saveErr, setSaveErr] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const [review,setReview]=useState<AgentReview>();
  const [prompt, setPrompt] = useState('Reply with the single word OK.');
  const [model, setModel] = useState('');
  const [reply, setReply] = useState<AgentReply | null>(null);
  const [askErr, setAskErr] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);

  const load = useCallback(async () => {
    try {
      const [r, c] = await Promise.all([agentRoutes({ tenant }), agentConfig({ tenant })]);
      setRoutes(r);
      setConfig(c.content ?? '');
      setConfigPath(c.path ?? c.write_path);
      setConfigDirty(false);
      setErr(null);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    }
  }, [tenant]);

  useEffect(() => { void load(); }, [load]);

  async function save() {
    setReview(undefined);
    setSaving(true);
    setSaveErr(null);
    setSaved(null);
    try {
      const res = await saveAgentConfig(config, { tenant });
      setSaved(`Saved to ${res.path} — ${res.routes} route(s).`);
      await load();
    } catch (e) {
      setSaveErr(e instanceof Error ? e.message : String(e));
    } finally {
      setSaving(false);
    }
  }

  async function ask(dispatch=false) {
    if(asking || (dispatch && !review)) return;
    const request={prompt,model:model.trim() || undefined,timeout_seconds:180};
    setReview(undefined);
    setAsking(true);
    setAskErr(null);
    setReply(null);
    try {
      if (!dispatch) {
        const result=await reviewAgent(request,{tenant});
        if(!result.review_id || result.workspace!==tenant) throw new Error('Route review unavailable for this workspace.');
        setReview(result);
        return;
      }
      setReply(await askAgent(
        { ...request,expected_review:review!.review_id },
        { tenant },
      ));
    } catch (e) {
      setAskErr(e instanceof Error ? e.message : String(e));
    } finally {
      setAsking(false);
    }
  }

  const aliases = routes?.rows.filter((r) => r.alias) ?? [];
  const providers = routes?.rows.filter((r) => !r.alias) ?? [];

  return (
    <div className={styles.opGrid}>
      <Panel
        title="Routes"
        actions={<Button variant="ghost" onClick={() => void load()}>Refresh</Button>}
      >
        {err && <ErrorText className={styles.runErrBox}>{err}</ErrorText>}
        {routes == null ? <LoadingText>Reading the agent catalog…</LoadingText> : (
          <>
            <Muted>
              config: <code>{routes.config ?? 'none found'}</code>
              {routes.default && <> · default route: <code>{routes.default}</code></>}
              {' · '}keys resolve from the process environment, then{' '}
              <code>secrets/{routes.secret_file}</code>
            </Muted>

            {!routes.config && (
              <Banner variant="info">
                No agents.json was found. The routes below are the built-in providers; saving the
                editor writes a file at <code>{configPath}</code>.
              </Banner>
            )}

            <div className={styles.tableWrap}>
              <Table className={styles.table}>
                <thead>
                  <tr>
                    <th scope="col">route</th>
                    <th scope="col">provider</th>
                    <th scope="col">model</th>
                    <th scope="col">auth</th>
                    <th scope="col">credential</th>
                    <th scope="col">endpoint</th>
                  </tr>
                </thead>
                <tbody>
                  {[...aliases, ...providers].map((r) => (
                    <tr key={`${r.alias ? 'a' : 'p'}:${r.name}`}>
                      <td>
                        {r.name}
                        {r.alias && <Badge className={styles.badge}>alias</Badge>}
                        {r.default && <Badge className={styles.badge}>default</Badge>}
                      </td>
                      <td>{r.provider}</td>
                      <td className={r.model ? undefined : styles.cancelled}>
                        {/* A null model means no model is named for the route; only
                            the anthropic provider declares a default model. */}
                        {r.model ?? 'not set — name one as provider/model'}
                      </td>
                      <td>{r.auth}</td>
                      <td className={r.credentialed ? styles.ok : styles.failed}>
                        {r.credentialed ? 'resolved' : 'missing'}
                        <span className={styles.credSource}>{r.credential_source}</span>
                      </td>
                      <td title={r.base_url}>
                        <code className={styles.queryCell}>{r.base_url || '—'}</code>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </Table>
            </div>
          </>
        )}
      </Panel>

      <Panel title="Test a route">
        <Muted>
          Review the destination before sending data outside Laplace. Leave the model blank for the default route.
        </Muted>
        <label className={styles.field}>
          <span>model — alias, provider/model, or a vendor-branded name</span>
          <Input value={model} disabled={asking} onChange={(e) => {setReview(undefined);setReply(null);setModel(e.target.value)}} placeholder="(default)" />
        </label>
        <label className={styles.field}>
          <span>prompt</span>
          <TextArea aria-label="External prompt" rows={3} value={prompt} disabled={asking} onChange={(e) => {setReview(undefined);setReply(null);setPrompt(e.target.value)}} />
        </label>
        {review ? <section aria-label="External dispatch review">
          <p>{review.workspace} · {review.provider} / {review.model}</p>
          <code>{review.destination}</code>
          <p>The provider receives the prompt above{review.has_system ? ' and configured system instructions' : ''}. Output limit {review.max_tokens ?? 'provider default'}. Price unavailable. Provider charges may apply.</p>
          <Button disabled={asking || saving} onClick={()=>void ask(true)}>Send to external provider</Button>
          <Button variant="ghost" onClick={()=>setReview(undefined)}>Cancel</Button>
        </section> : <Button onClick={() => void ask()} loading={asking} disabled={asking || saving || !prompt.trim()}>Review external request</Button>}

        {askErr && <ErrorText className={styles.runErrBox}>{askErr}</ErrorText>}
        {reply && (
          <>
            <Muted>
              External response · {reply.provider}/{reply.model} · {reply.finish_reason ?? 'no finish reason'} ·{' '}
              {reply.input_tokens ?? '—'} in / {reply.output_tokens ?? '—'} out ·{' '}
              {Math.round(reply.provider_ms)}ms · attempt {reply.attempts}
            </Muted>
            {/* A refusal or block returns an empty reply with its reason in `note`;
                the note is rendered so an empty reply is not read as a dead route. */}
            {reply.note && <Banner variant="warning">{reply.note}</Banner>}
            <pre className={styles.replyBox}>{reply.reply || '(empty)'}</pre>
          </>
        )}
      </Panel>

      <Panel
        title={`agents.json${configPath ? ` — ${configPath}` : ''}`}
        actions={
          <Button onClick={() => void save()} loading={saving} disabled={!configDirty || asking}>
            Save
          </Button>
        }
        className={styles.wideCell}
      >
        <Muted>
          Routing only. Keys are named here (<code>api_key_env</code>) and read from the
          environment or the secrets file — an inline <code>api_key</code> is refused, because this
          file is published into the shared app directory by the deploy. The document is validated
          by the same parser every call uses before anything is written.
        </Muted>
        <TextArea
          rows={18}
          spellCheck={false}
          value={config}
          onChange={(e) => { setConfig(e.target.value); setConfigDirty(true); setSaved(null); }}
          placeholder='{ "default": "house", "agents": { "house": { "provider": "anthropic", "model": "claude-opus-5" } } }'
        />
        {saveErr && <ErrorText className={styles.runErrBox}>{saveErr}</ErrorText>}
        {saved && <Banner variant="info">{saved}</Banner>}
      </Panel>
    </div>
  );
}
