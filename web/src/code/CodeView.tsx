import { useState } from 'react';
import {
  Badge,
  Button,
  TableScroll,
  Chip,
  ErrorText,
  Field,
  Input,
  Muted,
  Panel,
  Select,
  Table,
  Td,
  TextArea,
  Th,
} from '@ui';
import { describeFailure } from '../api/client';
import { EntityLink } from '../explore/components/EntityLink';
import { useAppStore } from '../store';
import { completeCode, searchCode, type CodeCompletionResponse, type CodeSearchResult } from './api';
import styles from './CodeView.module.css';

const CODE_LANGUAGES = [
  'c',
  'cpp',
  'c-sharp',
  'python',
  'rust',
  'go',
  'javascript',
  'typescript',
  'java',
  'bash',
  'sql',
  'lua',
  'ruby',
  'julia',
  'kotlin',
  'cuda',
  'fortran',
  'llvm',
] as const;

export function CodeView() {
  const { tenant, quoteId } = useAppStore();
  const [prompt, setPrompt] = useState('');
  const [language, setLanguage] = useState<string>('c');
  const [maxAttempts, setMaxAttempts] = useState('4');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [result, setResult] = useState<CodeCompletionResponse | null>(null);

  const [searchQuery, setSearchQuery] = useState('');
  const [searchPath, setSearchPath] = useState('');
  const [offset,setOffset]=useState(0);
  const [status,setStatus]=useState<number>();
  const [searchBusy, setSearchBusy] = useState(false);
  const [searchErr, setSearchErr] = useState<string | null>(null);
  const [searchData, setSearchData] = useState<CodeSearchResult | null>(null);

  async function runCodeOoda() {
    if (!prompt.trim() || busy) return;
    setBusy(true);
    setResult(null);
    setErr(null);
    try {
      const { status: httpStatus,data } = await completeCode({
        model: 'laplace-code-001',
        prompt,
        code_language: language,
        max_attempts: Math.min(8, Math.max(1, Number(maxAttempts) || 4)),
      }, { tenant, quoteId });
      setStatus(httpStatus);
      setResult(data);
    } catch (e) {
      setErr(describeFailure(e).message);
    } finally {
      setBusy(false);
    }
  }

  async function runCodeSearch(start=0) {
    if (!searchQuery.trim() || searchBusy) return;
    setSearchBusy(true);
    setSearchData(null);
    setSearchErr(null);
    try {
      const data = await searchCode({
        query: searchQuery,
        path: searchPath.trim() || null,
        limit: 20,
        offset:start,
        reindex:false,
      }, { tenant, quoteId });
      if(!Array.isArray(data?.rows)) throw new Error('Missing code search rows.');
      setOffset(start);
      setSearchData(data);
    } catch (e) {
      setSearchErr(describeFailure(e).message);
    } finally {
      setSearchBusy(false);
    }
  }

  const hits = searchData?.rows ?? [];
  const verified=status===200 && result?.verified && !!result.candidate_id && result.attempts.some(
    a=>a.candidate_id===result.candidate_id && a.verified && a.tool_available && !a.timed_out && Number(a.exit_code)===0);
  function editQuery(){
    setSearchData(null);setSearchErr(null);setOffset(0);
  }

  return (
    <div className={styles.page}>
      <header className={styles.hero}>
        <div>
          <h2>Code OODA &amp; Repair</h2>
          <Muted>
            Search recorded code or request a candidate. Review each tool, exit code and output before using it.
          </Muted>
        </div>
        <Badge>model: laplace-code-001</Badge>
      </header>

      <div className={styles.grid}>
        <Panel title="Toolchain-verified code generation">
          <div className={styles.stack}>
            <div className={styles.row2}>
              <Field label="Tree-sitter language">
                <Select aria-label="Tree-sitter language" value={language} disabled={busy} onChange={(e) => {setResult(null);setLanguage(e.target.value)}}>
                  {CODE_LANGUAGES.map((lang) => (
                    <option key={lang} value={lang}>{lang}</option>
                  ))}
                </Select>
              </Field>
              <Field label="Max OODA attempts (1–8)">
                <Input
                  type="number"
                  min={1}
                  max={8}
                  value={maxAttempts}
                  disabled={busy} onChange={(e) => {setResult(null);setMaxAttempts(e.target.value)}}
                />
              </Field>
            </div>
            <Field label="Code prompt / specification">
              <TextArea
                rows={6}
                value={prompt}
                placeholder="Write a bounded-memory ring buffer in C…"
                disabled={busy} onChange={(e) => {setResult(null);setPrompt(e.target.value)}}
              />
            </Field>
            <div>
              <Button onClick={() => void runCodeOoda()} loading={busy} disabled={busy || !prompt.trim()}>
                Run Code OODA pass
              </Button>
            </div>
            {err && <ErrorText role="alert">{err}</ErrorText>}

            {result && (
              <div className={styles.stack}>
                <div className={styles.statusRow}>
                  <Chip variant={verified ? 'engineOk' : 'engineMissing'}>
                    {verified ? 'Candidate passed recorded tool check' : `Unverified (${result.failure_kind ?? 'no matching successful attempt'})`}
                  </Chip>
                  <span>HTTP {status} · receipt <code>{result.id}</code></span>
                  <span>language: <code>{result.code_language}</code></span>
                  {result.candidate_id && <span>candidate: <code>{result.candidate_id}</code></span>}
                </div>

                {result.code ? (
                  <pre className={styles.codeBlock}><code>{result.code}</code></pre>
                ) : (
                  <Muted>No code candidate emitted.</Muted>
                )}

                {result.attempts.length > 0 && (
                  <div className={styles.attempts}>
                    <h4>OODA Toolchain Verification Rounds ({result.attempts.length})</h4>
                    <Table>
                      <thead>
                        <tr>
                          <Th>#</Th>
                          <Th>Status</Th>
                          <Th>Tool</Th>
                          <Th>Exit</Th>
                          <Th>Candidate</Th>
                        </tr>
                      </thead>
                      <tbody>
                        {result.attempts.map((a) => (
                          <tr key={`${a.attempt}:${a.candidate_id}`}>
                            <Td>{a.attempt}</Td>
                            <Td>
                              {a.timed_out ? 'TIMEOUT' : !a.tool_available ? 'NO TOOL' : a.verified && Number(a.exit_code)===0 ? 'PASS' : 'FAIL'}
                            </Td>
                            <Td><code>{a.tool}</code></Td>
                            <Td>{a.exit_code}</Td>
                            <Td><code>{a.candidate_id}</code></Td>
                          </tr>
                        ))}
                      </tbody>
                    </Table>
                    {result.attempts.map((a) => (a.stdout || a.stderr) ? (
                      <details key={`log:${a.attempt}`} open={!a.verified && a.attempt === result.attempts.length}>
                        <summary>Attempt #{a.attempt} ({a.tool}) output</summary>
                        {a.stdout && <pre className={styles.toolLog}>{a.stdout}</pre>}
                        {a.stderr && <pre className={styles.toolLog}>{a.stderr}</pre>}
                      </details>
                    ) : null)}
                  </div>
                )}
              </div>
            )}
          </div>
        </Panel>

        <Panel title="Code substrate search">
          <div className={styles.stack}>
            <Field label="Query">
              <Input
                value={searchQuery}
                placeholder="Terms in ingested code…"
                disabled={searchBusy} onChange={(e) => {editQuery();setSearchQuery(e.target.value)}}
              />
            </Field>
            <Field label="Path filter (optional)">
              <Input
                value={searchPath}
                placeholder="e.g. src/forward/"
                disabled={searchBusy} onChange={(e) => {editQuery();setSearchPath(e.target.value)}}
              />
            </Field>
            <Muted>Search uses ingested files. Reindexing is unavailable over HTTP.</Muted>
            <div>
              <Button variant="ghost" onClick={() => void runCodeSearch()} loading={searchBusy} disabled={searchBusy || !searchQuery.trim()}>
                Search code
              </Button>
            </div>
            {searchErr && <ErrorText role="alert">{searchErr}</ErrorText>}
            {searchData && <>
              <p>Query <EntityLink idHex={searchData.query_entity_id} label={searchData.query_entity_id}/> · offset {offset} · {searchData.indexed_files} files on this page</p>
              {hits.length===0 ? <Muted>No code matches on this page.</Muted> : <TableScroll><Table>
                <thead><tr><Th>Recorded unit</Th><Th>Source file</Th><Th>Page ranking</Th></tr></thead>
                <tbody>{hits.map((m,i)=><tr key={m.file_id+':'+m.unit_id+':'+i}>
                  <Td>{m.unit_id ? <EntityLink idHex={m.unit_id} label={m.unit_id}/> : 'Unit ID unavailable'}
                    <p>{m.kind} · {m.language}</p>
                    {m.snippet && <pre className={styles.toolLog}>{m.snippet}</pre>}</Td>
                  <Td><EntityLink idHex={m.file_id} label={m.path || m.name || m.file_id}/><br/><code>{m.file_id}</code></Td>
                  <Td>Matched keys {m.matched_key_count ?? '—'}<br/>Word overlap {m.word_overlap ?? '—'}<br/>Fréchet {m.frechet_distance ?? '—'}<br/>Centroid {m.centroid_distance ?? '—'}</Td>
                </tr>)}</tbody>
              </Table></TableScroll>}
              <div className={styles.statusRow}>
                <Button disabled={!offset || searchBusy} onClick={()=>void runCodeSearch(offset-20)}>Previous page</Button>
                <Button disabled={hits.length<20 || searchBusy} onClick={()=>void runCodeSearch(offset+20)}>Next page</Button>
              </div>
            </>}
          </div>
        </Panel>
      </div>
    </div>
  );
}
