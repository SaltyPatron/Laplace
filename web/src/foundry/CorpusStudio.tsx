import { useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Button, ErrorText, Field, Input, Muted, Panel, TextArea } from '@ui';
import { apiPost, plainMessage } from '../api/client';
import { usePlatformAccess } from '../auth/access';
import { useAppStore } from '../store';
import styles from './FoundryView.module.css';

type Lint={valid:boolean;errors:string[];warnings:string[];summary:{trust_class?:string}};
type Execution={executed:boolean;ok:boolean;timed_out:boolean;exit_code:number|null;lint:Lint;stderr:string};
type Preview=Execution & {claims_count:number;records_count:number;claims:string[];obligations:string[]};
type Admission=Execution & {source:string;witness:string;trust_class:string};
type Action='draft'|'lint'|'inspect'|'admit';

export function CorpusStudio(){
  const {permissions}=usePlatformAccess();
  const {tenant,authorityRevision}=useAppStore();
  if(!permissions.includes('platform.read')) return <Muted>Corpus recipes require platform read access. Workspace model recipes are available below.</Muted>;
  return <Editor key={authorityRevision} tenant={tenant} mayAdmit={permissions.includes('ingestion.manage')}/>;
}

function Editor({tenant,mayAdmit}:{tenant:string;mayAdmit:boolean}){
  const [filename,name]=useState('');
  const [sample,editSample]=useState('');
  const [dsl,editDsl]=useState('');
  const [source,setSource]=useState('');
  const [witness,setWitness]=useState('');
  const [lint,setLint]=useState<Lint>();
  const [preview,inspect]=useState<Preview>();
  const [review,setReview]=useState(false);
  const [admission,record]=useState<Admission>();
  const [error,fail]=useState('');
  const [action,setAction]=useState<Action>();
  const guard=useRef(false);
  const bytes=new TextEncoder().encode(sample).length;
  const ready=!!filename.trim() && bytes>0 && bytes<=2097152;
  const valid=/^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$/.test(source) && !!witness.trim();
  function clear(){
    setLint(undefined);inspect(undefined);setReview(false);record(undefined);fail('');
  }
  async function run(next:Action){
    if(guard.current) return;
    if(next==='admit' && !(mayAdmit && review && valid && preview?.ok && preview.executed && preview.lint.valid)) return;
    guard.current=true;
    setAction(next);
    if(next!=='admit') clear();
    else {setReview(false);inspect(undefined)}
    const url='/v1/recipe-studio/'+next;
    const body={filename,sample,recipe_dsl:dsl};
    try{
      if(next==='draft'){
        const draft=await apiPost<{recipe_dsl:string;lint:Lint}>(url,{filename,sample},{tenant});
        editDsl(draft.recipe_dsl);setLint(draft.lint);
      } else if(next==='lint') setLint(await apiPost<Lint>(url,{filename,recipe_dsl:dsl},{tenant}));
      else if(next==='inspect'){
        const result=await apiPost<Preview>(url,body,{tenant});
        setLint(result.lint);inspect(result);
      } else {
        const result=await apiPost<Admission>(url,{...body,source_name:source,witness_name:witness.trim()},{tenant});
        record(result);setLint(result.lint);
      }
    }catch(e){fail((next==='admit'?'Admission unconfirmed. Check ingestion history before another attempt. ':'')+plainMessage(e))}
    finally{guard.current=false;setAction(undefined)}
  }
  return <Panel title="Corpus Recipe Studio"><div className={styles.stack}>
    <Muted>Use a permitted text sample. Draft, lint and offline inspection send it or its recipe to the server. Only admission writes corpus data.</Muted>
    <Field label="Sample filename"><Input disabled={!!action} value={filename} onChange={e=>{name(e.target.value);clear()}}/></Field>
    <Field label="Sample text"><TextArea disabled={!!action} rows={4} value={sample} onChange={e=>{editSample(e.target.value);clear()}}/></Field>
    <Muted>{bytes.toLocaleString()} UTF-8 bytes · 2 MiB inspection limit</Muted>
    <Field label="Corpus recipe DSL"><TextArea disabled={!!action} rows={7} value={dsl} onChange={e=>{editDsl(e.target.value);clear()}}/></Field>
    <div className={styles.actions}>
      <Button disabled={!!action||!ready} onClick={()=>void run('draft')}>{dsl?'Replace with draft':'Draft recipe'}</Button>
      <Button disabled={!!action||!dsl.trim()} onClick={()=>void run('lint')}>Lint recipe</Button>
      <Button disabled={!!action||!ready||!dsl.trim()} onClick={()=>void run('inspect')}>Inspect sample</Button>
    </div>
    {action && <p role="status">Running {action}…</p>}
    {error && <ErrorText role="alert">{error}</ErrorText>}
    {lint && <div role="status">{lint.valid?'Lint passed':'Lint failed'}
      {[...lint.errors,...lint.warnings].map((message,i)=><p key={i}>{message}</p>)}</div>}
    {preview && (preview.executed && preview.ok && !preview.timed_out && preview.lint.valid ? <>
      <p>{preview.records_count} records · {preview.claims_count} claims · offline inspection</p>
      <details><summary>Preview claims and obligations</summary>
        <pre>{JSON.stringify({claims:preview.claims,obligations:preview.obligations},null,2)}</pre></details>
      {mayAdmit ? <>
        <Field label="Source name" help="Use letters or numbers first, then letters, numbers, periods, underscores or hyphens."><Input maxLength={128} value={source} onChange={e=>{setSource(e.target.value);setReview(false)}}/></Field>
        <Field label="Witness name"><Input value={witness} onChange={e=>{setWitness(e.target.value);setReview(false)}}/></Field>
        {review ? <div><p>Write {filename} to the platform corpus under {source}, witnessed by {witness} · trust {preview.lint.summary.trust_class || 'UserCuratedResource'}</p>
          <Button onClick={()=>void run('admit')}>Admit sample</Button>
          <Button variant="ghost" onClick={()=>setReview(false)}>Cancel admission</Button></div>
          : <Button disabled={!valid||!!action} onClick={()=>setReview(true)}>Review admission</Button>}
      </> : <Muted>Admission requires ingestion.manage permission.</Muted>}
    </> : <ErrorText>Inspection failed. {preview.stderr}</ErrorText>)}
    {admission && <div role="status">
      <p>{admission.executed && admission.ok && !admission.timed_out?'Admission command completed':'Admission unconfirmed'} · {admission.source} · {admission.witness} · {admission.trust_class}</p>
      <Muted>The command returned no run or registration ID. These links search by name.</Muted>
      <Link to={'/operator?section=ingest&source='+encodeURIComponent(admission.source)}>Find runs</Link> · <Link to={'/explore/sources?sources='+encodeURIComponent(admission.source)}>Find registration</Link>
    </div>}
  </div></Panel>;
}
