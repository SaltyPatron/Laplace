// Live Explore acceptance. Save only the graph, never the key or billing receipt.
import { chromium } from 'playwright';
import { readFile, writeFile } from 'node:fs/promises';
import assert from 'node:assert/strict';

const site = new URL(process.env.LAPLACE_DEV_URL).origin;
const key = process.env.LAPLACE_API_KEY;
if (!key) throw Error('Supply a temporary development inspection key.');
const title = 'ff647641f96b33b84ff03f637a133060';
const space = '00263ca9f57f7177f495e3711f8cdd59';
const shared = 'c571be75f55c80c2041192a5478e4c77';
const out = process.argv[2];
const traces = process.argv.slice(3);
// Read the independently verified admission receipts for this release.
// The same source bytes can have different roots after a recipe correction.
const reading = async (source, name) => {
  const filename = process.env[name];
  if (!filename) throw Error('Set '+name+' to the verify_riemann.py JSON for '+source);
  const r = JSON.parse(await readFile(filename,'utf8'));
  assert.equal(r.source,source);
  assert.equal(r.database,'laplace');
  assert.equal(r.host.toUpperCase(),'HART-DESKTOP');
  for(const id of [r.witness,r.collection]) assert.match(id,/^[0-9a-f]{32}$/);
  return r;
};
const admissions = traces.length ? [] : await Promise.all([
  reading('openai-erh-2026','LAPLACE_DECEMBER_READING'),
  reading('alpoge-rh-2026','LAPLACE_NOVEMBER_READING'),
]);
const browser = await chromium.launch({channel:process.env.PLAYWRIGHT_CHANNEL || undefined, headless:true});
const page = await browser.newPage({viewport:{width:1536,height:1080}});
page.setDefaultTimeout(60000);
const faults = [];
const path = id => site+'/explore/entity/'+id+'?lens=graph';
const nav = page.getByRole('navigation',{name:'Recenter graph'});
const follow = id => nav.locator('a[data-handle="'+id+'"]').first();
const placement = (id,ordinal) => nav.locator(
  'a[data-handle="'+id+'"][data-kind="path"][data-position="'+ordinal+'"]');
const pageGraph = async (id, action, hops=4, fan=24) => {
  const [resp] = await Promise.all([
    page.waitForResponse(r=>r.url().includes('/'+id+'/graph?hops='+hops+'&fanout='+fan+'&')),
    action(),
  ]);
  assert.equal(resp.status(),200);
  const {graph} = await resp.json();
  assert.equal(graph.id_hex,id);
  assert.equal(graph.hops,hops);
  assert.equal(graph.fanout,fan);
  const ids = new Map(graph.nodes.map(n=>[n.id_hex,n.hop]));
  assert.equal(ids.get(id),0);
  assert.equal(ids.size,graph.nodes.length);
  assert.ok(ids.size<=graph.max_nodes);
  for(const e of graph.edges) {
    assert.ok(ids.has(e.source_id_hex) && ids.has(e.target_id_hex));
    assert.ok(e.hop<=hops);
    if(e.kind==='path') {
      assert.ok(e.ordinal>0 && e.run_length>=1);
      assert.equal(e.witnesses,0);
      assert.ok(e.matches==null);
    }
  }
  await nav.waitFor();
  await page.getByText(new RegExp(graph.nodes.length+' subjects · '+graph.edges.length+' links')).first().waitFor();
  console.log(id,graph.nodes.length,'nodes',graph.edges.length,'links',hops,'hops',fan,'fanout');
  return graph;
};
try {
  await page.route('**/*',route=>{
    const req=route.request(),u=new URL(req.url());
    return u.origin===site && u.pathname.startsWith('/v1/') ?
      route.continue({headers:{...req.headers(),authorization:'Bearer '+key}}) : route.continue();
  });
  page.on('pageerror',e=>faults.push(e.message.slice(0,140)));
  page.on('response',r=>{
    const u=new URL(r.url());
    if(u.pathname.startsWith('/v1/') && r.status()>=400) faults.push(r.status()+' '+u.pathname);
  });
  if (traces.length) {
    // Recenter at each nested syntax ID. A label, a shared spelling, or a
    // separate lexical-reference vote cannot substitute for any placement.
    for (const file of traces) {
      const {identifier: t} = JSON.parse(await readFile(file,'utf8'));
      const ids=[t.syntax,t.declaration_syntax,t.body,t.handle];
      let graph=await pageGraph(ids[0],()=>page.goto(path(ids[0]),{waitUntil:'domcontentloaded'}));
      for(let i=0;i<t.ordinals.length;i++){
        const pos=t.ordinals[i], next=ids[i+1];
        const edge=graph.edges.find(e=>e.source_id_hex===ids[i] && e.target_id_hex===next &&
          e.kind==='path' && e.ordinal===pos);
        if(!edge){
          // An ordered position may be outside the initial page of children.
          const settings=page.locator('summary').filter({hasText:'Graph settings'});
          await settings.click();
          await page.getByLabel('Hop depth',{exact:true}).fill('1');
          await page.getByLabel('Fanout per parent',{exact:true}).fill('256');
          await settings.click();
          graph=await pageGraph(ids[i],()=>page.getByRole('button',{name:'Walk again'}).click(),1,256);
          assert.ok(graph.edges.some(e=>e.source_id_hex===ids[i] && e.target_id_hex===next &&
            e.kind==='path' && e.ordinal===pos));
        }
        const entry=placement(next,pos);
        await entry.first().waitFor();
        // Use the rendered graph URL, including its subject and lens.
        assert.equal(new URL(await entry.first().getAttribute('href'),site).href,path(next));
        graph=await pageGraph(next,()=>page.goto(path(next),{waitUntil:'domcontentloaded'}));
      }
      assert.equal(graph.label,t.name);
      assert.ok(graph.edges.some(e=>e.kind==='consensus' && e.claim_id_hex===t.declaration &&
        e.source_id_hex===t.target && e.target_id_hex===t.handle && e.matches>0));
      console.log('Syntax and declaration verified',t.name,t.ordinals);
    }
    assert.deepEqual(faults,[]);
  } else {
  const [{witness,collection},{witness:november}] = admissions;
  assert.notEqual(witness,november);
  const first = await pageGraph(title,()=>page.goto(path(title),{waitUntil:'domcontentloaded'}));
  if(out) await writeFile(out+'.json',JSON.stringify(first,null,2));
  const positions = first.edges.filter(e=>e.source_id_hex===title && e.target_id_hex===space).map(e=>e.ordinal);
  assert.deepEqual(positions,[2,4,6,8]);
  assert.equal(await nav.locator('a[data-handle="'+space+'"]').count(),4);
  assert.ok(first.edges.some(e=>e.source_id_hex===witness && e.target_id_hex===collection));
  assert.ok(first.edges.some(e=>e.source_id_hex===collection && e.hop===3));
  assert.ok(first.edges.some(e=>e.source_id_hex===witness && e.kind==='attestation' && e.matches>0));
  assert.ok(first.edges.some(e=>e.kind==='consensus' && e.witnesses>0 && e.claim_id_hex));
  const canvas = page.locator('canvas:visible').first();
  await canvas.waitFor();
  await canvas.scrollIntoViewIfNeeded();
  await page.waitForFunction(()=> {
    const el=[...document.querySelectorAll('canvas')].find(c=>c.clientWidth>0 && c.clientHeight>0);
    const ctx=el?.getContext('2d');
    if(!ctx) return false;
    const {data}=ctx.getImageData(0,0,el.width,el.height);
    const pixels = new Uint32Array(data.buffer);
    let ink=0;
    for(let i=1;i<pixels.length;i+=4) if(pixels[i]!==pixels[0]) ink++;
    return ink>500;
  });
  if(out) await page.screenshot({path:out+'.png'});
  const settings=page.locator('summary').filter({hasText:'Graph settings'});
  const deepWalk=async id=>{
    await settings.click();
    await page.getByLabel('Hop depth',{exact:true}).fill('8');
    await page.getByLabel('Maximum graph nodes',{exact:true}).fill('1024');
    await settings.click();
    const graph=await pageGraph(id,()=>page.getByRole('button',{name:'Walk again'}).click(),8,24);
    assert.equal(graph.max_nodes,1024);
    assert.ok(graph.truncated);
    if(out) await writeFile(out+'-'+id+'.json',JSON.stringify(graph,null,2));
    return graph;
  };
  const deep=await deepWalk(title);
  const manuscript=admissions[0].file_id;
  assert.ok(deep.edges.some(e=>e.source_id_hex===collection && e.target_id_hex===manuscript &&
      e.ordinal===admissions[0].ordinal && e.kind==='path'));
  const predicates=g=>new Set(g.edges.filter(e=>e.kind==='consensus' && e.claim_id_hex &&
    e.predicate_id_hex && e.witnesses>0 && e.matches>0).map(e=>e.type));
  for (const relation of ['declaration signature','implemented by','imported module'])
    assert.ok(predicates(deep).has(relation),'Missing witnessed '+relation);
  const selectReading=page.getByLabel('Filter returned graph links',{exact:true});
  async function checkReading(graph,reading,expected,omitted) {
    const requests=[];
    const count=req=>{if(new URL(req.url()).pathname.endsWith('/graph')) requests.push(req.url());};
    page.on('request',count);
    try {
      await selectReading.selectOption(reading);
      await page.waitForURL(url => url.searchParams.get('reading')===reading);
      const query=new URL(page.url()).searchParams;
      assert.equal(query.get('reading'),reading);
      assert.equal(query.get('hops'),String(graph.hops));
      assert.equal(query.get('max_nodes'),String(graph.max_nodes));
      // Inspect the full relation counts. The export grid pages its rows.
      const n=graph.edges.filter(e=>e.kind==='consensus' && e.type===expected).length;
      assert.ok(n>0);
      await page.getByRole('button',{name:expected+' '+n,exact:true}).waitFor();
      assert.equal(await page.getByRole('button',{name:new RegExp('^'+omitted+' [0-9]+$')}).count(),0);
      assert.equal(await nav.locator('a[data-kind="path"]').count(),0);
      await selectReading.selectOption('all');
      await page.waitForURL(url => !url.searchParams.has('reading'));
      assert.deepEqual(requests,[]);
    } finally { page.off('request',count); }
  }
  await checkReading(deep,'signatures','declaration signature','implemented by');
  assert.deepEqual(deep.edges.filter(e=>e.source_id_hex===title && e.target_id_hex===space)
    .map(e=>e.ordinal),positions);
  await settings.click();
  await page.getByLabel('Hop depth',{exact:true}).fill('1');
  await page.getByLabel('Fanout per parent',{exact:true}).fill('2');
  await settings.click();
  const small=await pageGraph(title,()=>page.getByRole('button',{name:'Walk again'}).click(),1,2);
  assert.equal(small.nodes.length,3);
  assert.equal(small.truncated,true);
  assert.ok(small.nodes.every(n=>n.hop<=1));
  await pageGraph(title,()=>page.goto(path(title),{waitUntil:'domcontentloaded'}));
  await follow(witness).waitFor();
  const root = await pageGraph(witness,()=>follow(witness).click());
  assert.ok(root.edges.some(e=>e.source_id_hex===witness && e.target_id_hex===title));
  assert.ok(root.edges.some(e=>e.kind==='attestation' && e.source_id_hex===witness));
  await follow(collection).waitFor();
  const cross = await pageGraph(shared,()=>page.goto(path(shared),{waitUntil:'domcontentloaded'}));
  for(const id of [witness,november]){
    assert.ok(cross.edges.some(e=>e.source_id_hex===id && e.target_id_hex===shared &&
      e.kind==='attestation' && e.witnesses>=2 && e.matches>1));
    await follow(id).waitFor();
  }
  await pageGraph(manuscript,()=>page.goto(path(manuscript),{waitUntil:'domcontentloaded'}));
  const paper=await deepWalk(manuscript);
  for(const relation of ['cites','defines label','formula'])
    assert.ok(predicates(paper).has(relation),'Missing witnessed '+relation);
  await checkReading(paper,'manuscript','formula','implemented by');
  assert.deepEqual(faults,[]);
  }
} catch(error) {
  if(out) await page.screenshot({path:out+'-error.png'});
  console.error('graph page',page.url(),faults.slice(0,5));
  throw error;
} finally { await browser.close(); }
