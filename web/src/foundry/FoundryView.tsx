import { ArtifactDownload } from './ArtifactDownload';
import { CorpusStudio } from './CorpusStudio';
import { useState } from 'react';
import {
  Badge,
  Banner,
  Button,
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
import { describeFailure, PaymentRequiredError } from '../api/client';
import { useAppStore } from '../store';
import {
  compileRecipe,
  exportSynthesis,
  quoteRecipe,
  quoteSynthesis,
  type RecipeCompileResponse,
  type RecipeQuoteResponse,
  type SynthesisExportResponse,
  type SynthesisQuoteResponse,
} from './api';
import styles from './FoundryView.module.css';

const STARTER_RECIPES: { id: string; label: string; json: string }[] = [
  {
    id: 'dense-4l',
    label: 'Dense 4-layer GQA (laplace-blake3-v1)',
    json: JSON.stringify({
      kind: 'laplace.recipe',
      name: 'laplace-foundry-dense4',
      structure: 'dense',
      hidden_size: 256,
      num_layers: 4,
      intermediate_size: 768,
      tie_embeddings: false,
      embed: { op: 'coord' },
      lm_head: { op: 'trajectory' },
      compile: 'continuation',
      layers: Array.from({ length: 4 }, () => ({
        kv_heads: 2,
        heads: [{ op: 'context' }, { op: 'context' }, { op: 'relation' }, { op: 'relation' }],
        ffn: { op: 'unary' },
      })),
    }, null, 2),
  },
  {
    id: 'dense-6l-tied',
    label: 'Dense 6-layer tied GQA (laplace-blake3-v1)',
    json: JSON.stringify({
      kind: 'laplace.recipe',
      name: 'laplace-foundry-dense6',
      structure: 'dense',
      hidden_size: 384,
      num_layers: 6,
      intermediate_size: 1024,
      tie_embeddings: true,
      embed: { op: 'coord' },
      lm_head: { op: 'trajectory' },
      compile: 'continuation',
      layers: Array.from({ length: 6 }, () => ({
        kv_heads: 2,
        heads: [
          { op: 'context' }, { op: 'context' }, { op: 'relation' },
          { op: 'relation' }, { op: 'highway' }, { op: 'consensus' },
        ],
        ffn: { op: 'unary' },
      })),
    }, null, 2),
  },
];

export function FoundryView() {
  const { tenant } = useAppStore();
  const [recipeText, setRecipeText] = useState(STARTER_RECIPES[0].json);
  const [recipeQuote, setRecipeQuote] = useState<RecipeQuoteResponse | null>(null);
  const [compiled, setCompiled] = useState<RecipeCompileResponse | null>(null);
  const [compileErr, setCompileErr] = useState<string | null>(null);
  const [compileBusy, setCompileBusy] = useState(false);

  const [format, setFormat] = useState<'gguf' | 'safetensors'>('gguf');
  const [filename, setFilename] = useState('laplace-blake3-v1.gguf');
  const [vocabSize, setVocabSize] = useState('32000');
  const [synthQuote, setSynthQuote] = useState<SynthesisQuoteResponse | null>(null);
  const [exported, setExported] = useState<SynthesisExportResponse | null>(null);
  const [exportErr, setExportErr] = useState<string | null>(null);
  const [exportBusy, setExportBusy] = useState(false);

  async function onQuoteRecipe() {
    setCompileBusy(true);
    setCompileErr(null);
    try {
      const q = await quoteRecipe(
        { tenant, action: 'compile', content_items: 1, commercial: false, private_export: false },
        { tenant },
      );
      setRecipeQuote(q);

    } catch (e) {
      setCompileErr(describeFailure(e).message);
    } finally {
      setCompileBusy(false);
    }
  }

  async function onCompileRecipe() {
    setCompileBusy(true);
    setCompileErr(null);
    try {
      const res = await compileRecipe({ recipe: recipeText }, { tenant, quoteId:recipeQuote?.quote_id });
      setCompiled(res);
      setRecipeQuote(null);
    } catch (e) {
      if (e instanceof PaymentRequiredError) {
        setCompileErr(`Payment required (${e.message}). Run Preflight recipe quote first.`);
      } else {
        setCompileErr(describeFailure(e).message);
      }
    } finally {
      setCompileBusy(false);
    }
  }

  async function onQuoteSynthesis() {
    setExportBusy(true);
    setExportErr(null);
    try {
      const q = await quoteSynthesis({
        tenant,
        vocab_size: Number(vocabSize),
        ...dimensions(),
        format,
      }, { tenant });
      setSynthQuote(q);

    } catch (e) {
      setExportErr(describeFailure(e).message);
    } finally {
      setExportBusy(false);
    }
  }

  async function onExportSynthesis() {
    setExportBusy(true);
    setExportErr(null);
    try {
      const shape = dimensions();
      const res = await exportSynthesis({
        recipe:recipeText, max_vocab:Number(vocabSize), hidden_dim:shape.hidden_size,
        num_layers:shape.num_layers,num_heads:shape.num_heads,
        format,
        filename: filename.trim() || null,
      }, { tenant, quoteId:synthQuote?.quote_id });
      setSynthQuote(null);
      setExported(res);
    } catch (e) {
      if (e instanceof PaymentRequiredError) {
        setExportErr(`Payment required (${e.message}). Run Preflight synthesis quote first.`);
      } else {
        setExportErr(describeFailure(e).message);
      }
    } finally {
      setExportBusy(false);
    }
  }

  const busy=compileBusy || exportBusy;
  function dimensions() {
    let r;
    try { r=JSON.parse(recipeText); } catch { throw new Error('Check the JSON recipe syntax.'); }
    if(r?.structure!=='dense' || !Array.isArray(r.layers) || !r.layers.length || r.layers.length!==r.num_layers)
      throw new Error('Supply a dense recipe with one layer definition per layer.');
    const heads=r.layers[0]?.heads?.length, kv=r.layers[0]?.kv_heads;
    if(![Number(vocabSize),heads,kv,r.hidden_size,r.intermediate_size,r.num_layers].every(n=>Number.isSafeInteger(n)&&n>0)
        || r.layers.some((layer:{heads?:unknown[];kv_heads?:number})=>layer?.heads?.length!==heads || layer?.kv_heads!==kv))
      throw new Error('Use positive integer dimensions and matching head counts across layers.');
    return {hidden_size:r.hidden_size,num_heads:heads,num_kv_heads:kv,num_layers:r.num_layers,
      intermediate_size:r.intermediate_size,tied_embeddings:r.tie_embeddings===true};
  }
  function changeRecipe(text:string) {
    setRecipeText(text); setCompiled(null); setRecipeQuote(null); setCompileErr(null);
    clearExport();
  }
  function clearExport(){
    setSynthQuote(null);setExported(null);setExportErr(null);
  }
  function amount(cents:unknown){
    return cents!=null && cents!=='' && Number.isFinite(Number(cents)) ? (Number(cents)/100).toFixed(2) : 'Price unavailable';
  }

  return (
    <div className={styles.page}>
      <header className={styles.hero}>
        <div>
          <h2>Foundry &amp; Recipe Studio</h2>
          <Muted>
            Compile JSON model recipes and export
            <code>laplace-blake3-v1</code> GGUF / Safetensors checkpoints from witnessed substrate trajectories.
          </Muted>
        </div>
        <div className={styles.badges}>
          <Badge>workspace: {tenant}</Badge>

        </div>
      </header>

      <CorpusStudio/>
      <fieldset disabled={busy} className={styles.grid}>
        <Panel title="Model recipe (JSON)">
          <div className={styles.stack}>
            <Field label="Starter template">
              <Select
                aria-label="Starter recipe template"
                onChange={(event) => {
                  const found = STARTER_RECIPES.find((r) => r.id === event.target.value);
                  if (found) changeRecipe(found.json);
                }}
              >
                {STARTER_RECIPES.map((r) => (
                  <option key={r.id} value={r.id}>{r.label}</option>
                ))}
              </Select>
            </Field>
            <Field label="Recipe definition (JSON)" help="Sent directly to POST /v1/recipe/compile.">
              <TextArea
                rows={12}
                value={recipeText}
                onChange={(e) => changeRecipe(e.target.value)}
                spellCheck={false}
              />
            </Field>
            <div className={styles.actions}>
              <Button onClick={() => void onCompileRecipe()} loading={compileBusy} disabled={compileBusy || !recipeText.trim()}>
                Compile recipe
              </Button>
              <Button variant="ghost" onClick={() => void onQuoteRecipe()} disabled={compileBusy}>
                Preflight recipe quote
              </Button>
            </div>
            {compileErr && <ErrorText role="alert">{compileErr}</ErrorText>}
            {recipeQuote && (
              <Banner>
                Quote <code>{recipeQuote.quote_id}</code> · {amount(recipeQuote.amount_cents)} {recipeQuote.currency} · {recipeQuote.status}
              </Banner>
            )}
            {compiled && (
              <dl className={styles.receipt}>
                <div><dt>Recipe ID (BLAKE3)</dt><dd><code>{compiled.recipe_id_hex}</code></dd></div>
                <div><dt>Name</dt><dd>{compiled.name}</dd></div>
                <div><dt>Structure</dt><dd>{compiled.structure}</dd></div>
                <div><dt>Hidden / Layers</dt><dd>{compiled.hidden_size} · {compiled.num_layers} layers</dd></div>
                <div><dt>Compile mode</dt><dd>{compiled.compile_mode}</dd></div>
              </dl>
            )}
          </div>
        </Panel>

        <Panel title="Mold-a-Model Export (laplace-blake3-v1)">
          <div className={styles.stack}>
            <div className={styles.row2}>
              <Field label="Export format">
                <Select aria-label="Export format" value={format} onChange={(e) => {
                  const next = e.target.value as 'gguf' | 'safetensors';
                  clearExport(); setFormat(next);
                  if (filename === 'laplace-blake3-v1.gguf' || filename === 'laplace-blake3-v1.safetensors') {
                    setFilename(`laplace-blake3-v1.${next}`);
                  }
                }}>
                  <option value="gguf">GGUF (laplace-blake3-v1)</option>
                  <option value="safetensors">Safetensors</option>
                </Select>
              </Field>
              <Field label="Output filename">
                <Input value={filename} onChange={(e) => {clearExport();setFilename(e.target.value)}} placeholder="laplace-blake3-v1.gguf" />
              </Field>
            </div>

            <Field label="Maximum vocabulary" help="Both the quote and export use this limit and the dense JSON recipe above.">
              <Input type="number" min={1} value={vocabSize} onChange={e=>{clearExport();setVocabSize(e.target.value)}}/>
            </Field>
            <Muted>Server-side export. Consumer compatibility must be verified for each artifact.</Muted>
            <div className={styles.actions}>
              <Button onClick={() => void onExportSynthesis()} loading={exportBusy} disabled={exportBusy}>
                Export Mold-a-Model checkpoint
              </Button>
              <Button variant="ghost" onClick={() => void onQuoteSynthesis()} disabled={exportBusy}>
                Preflight synthesis quote
              </Button>
            </div>

            {exportErr && <ErrorText role="alert">{exportErr}</ErrorText>}
            {synthQuote && (
              <Banner>
                Quote <code>{synthQuote.quote_id}</code> · {Number(synthQuote.estimated_parameters).toLocaleString()} est. params ·{' '}
                {amount(synthQuote.amount_cents)} {synthQuote.currency} · {synthQuote.status}
              </Banner>
            )}

            {exported && (
              <div className={styles.stack}>
                <dl className={styles.receipt}>
                  <div><dt>Export ID</dt><dd><code>{exported.id}</code></dd></div>
                  <div><dt>Format</dt><dd><code>{exported.format}</code></dd></div>
                  <div><dt>Server path</dt><dd><code>{exported.output_path}</code></dd></div>
                  <div><dt>Bytes written</dt><dd>{Number(exported.bytes).toLocaleString()} bytes</dd></div>
                  <div><dt>raw_weight_bytes_retained</dt><dd><code>{exported.raw_weight_bytes_retained ?? 'Unavailable'}</code></dd></div>
                  {exported.n_vocab != null && <div><dt>Open Merkle vocab</dt><dd>{Number(exported.n_vocab).toLocaleString()} entries</dd></div>}
                  {exported.n_edges != null && <div><dt>Consensus edges</dt><dd>{Number(exported.n_edges).toLocaleString()}</dd></div>}
                </dl>
                {exported.download_ticket && exported.sha256 ? <ArtifactDownload key={exported.id} ticket={exported.download_ticket} digest={exported.sha256} filename={filename.trim() || `laplace-export.${format}`} size={Number(exported.bytes)}/> : <Muted>No download ticket was issued. The server path is not a browser URL.</Muted>}
                {exported.billing?.royalties && exported.billing.royalties.length > 0 && (
                  <Table>
                    <thead>
                      <tr><Th>Source</Th><Th>Owner</Th><Th>share_bp</Th><Th>Hits</Th><Th>Royalty (cents)</Th></tr>
                    </thead>
                    <tbody>
                      {exported.billing.royalties.map((r) => (
                        <tr key={r.source_id}>
                          <Td><code>{r.source_id}</code></Td>
                          <Td>{r.source_owner_tenant ?? '—'}</Td>
                          <Td>{r.share_bp} / 10000</Td>
                          <Td>{Number(r.hit_count).toLocaleString()}</Td>
                          <Td>{Number(r.royalty_cents)}</Td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                )}
              </div>
            )}
          </div>
        </Panel>
      </fieldset>
    </div>
  );
}
