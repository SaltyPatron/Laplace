// Run against a published source with the JSON output of verify_riemann.py.
// Delay the label request to prove both navigation and rendering use live data.
import { chromium } from 'playwright';
import { readFile } from 'node:fs/promises';
import assert from 'node:assert/strict';

const site = new URL(process.env.LAPLACE_DEV_URL).origin;
const api = process.env.LAPLACE_API_KEY;
if (!api) throw Error('Supply a temporary development inspection key.');
const report = JSON.parse(await readFile(process.argv[2], 'utf8'));
const { witness: root, collection, file_id: file, syntax: ast, ordinal, files } = report;
const browser = await chromium.launch({ channel:process.env.PLAYWRIGHT_CHANNEL || undefined, headless:true });
const page = await browser.newPage({ viewport:{ width:1536,height:1000 } });
page.setDefaultTimeout(75000);
const faults = [];
const batches = [];
let release;
const barrier = new Promise(allowed => { release = allowed; });
const row = id => page.locator('[data-id="' + id + '"]').first();
const branch = (id, direction='children') => page.locator('[data-parent="' + id + '"][data-direction="' + direction + '"]').first();
const expand = async (id,n) => {
  const button = branch(id).getByRole('button',{name:new RegExp('^Expand '+n+' ')}).first();
  const child = await button.locator('..').getAttribute('data-id');
  await button.click();
  return child;
};
const toggle = async () => page.getByRole('button',{name:'Explore tree',exact:true}).click();
const close = async () => page.getByRole('button',{name:'Close tree',exact:true}).click();

try {
  await page.route('**/*',async route=>{
    const req=route.request();
    const u=new URL(req.url());
    if (u.origin!==site || !u.pathname.startsWith('/v1/')) return route.continue();
    if (u.pathname.endsWith('/labels')) {
      const ids=req.postDataJSON();
      batches.push(ids);
      if (new Set(ids).size!==ids.length || !ids.length || ids.length>64) faults.push('Invalid display batch');
      await barrier;
    }
    await route.continue({headers:{...req.headers(),authorization:'Bearer '+api}});
  });
  page.on('pageerror',e=>faults.push(e.message.slice(0,100)));
  page.on('response',async r=>{
    const u=new URL(r.url());
    if (!u.pathname.startsWith('/v1/')) return;
    if (r.status()>=400) faults.push(r.status()+' '+u.pathname);
    if (u.pathname.endsWith('/labels')) console.log('Label batch',r.status(),r.request().postDataJSON().length);
    if (/\/(branch|parents)$/.test(u.pathname)) {
      const result=await r.json().catch(()=>null);
      if (!result || JSON.stringify(result).includes('"label"')) faults.push('Invalid structural response');
      console.log(r.status(),u.pathname.slice(21),u.search.slice(0,32));
    }
  });
  await page.goto(site+'/explore/source/'+root,{waitUntil:'domcontentloaded'});
  await toggle();
  assert.equal(await expand(root,2),collection);
  if (ordinal > 24) {
    const field = branch(collection).getByRole('spinbutton').first();
    if (Math.ceil(ordinal / 24) === Math.ceil(files / 24))
      await branch(collection).getByRole('button',{name:'Last page',exact:true}).click();
    else {
      await field.fill(String(Math.ceil(ordinal / 24)));
      await field.press('Enter');
    }
  }
  assert.equal(await expand(collection,ordinal),file);
  const metadata = await expand(file,1);
  const packaging = await expand(metadata,2);
  assert.equal(await expand(packaging,2),ast);
  const first = branch(ast).locator('[data-id]').first();
  await first.waitFor({state:'visible'});
  assert.equal(batches.length,1,'Label read should be pending while the walk completes');
  console.log('Reached syntax with all labels pending', ast);
  release();
  await row(file).scrollIntoViewIfNeeded();
  await row(file).getByText(report.file, {exact:false}).waitFor();
  console.log('File name visible', report.file);
  await first.scrollIntoViewIfNeeded();
  if (report.file.endsWith('.tex')) {
    await first.getByText(/\\documentclass/).waitFor();
    assert.equal(await branch(ast).locator('[data-id]').count(),24);
    assert.ok(await branch(ast).locator('[data-shared="true"]').count()>0);
  } else {
    await first.getByText(/import|Statements/).waitFor();
  }
  console.log('First syntax row', (await first.innerText()).slice(0,94));
  await row(file).getByTitle('Show parents').click();
  await branch(file,'parents').locator('[data-id="' + collection + '"]').first().waitFor();
  console.log('Climbed from file to its collection');
  await close();

  const shared = report.filename_intersection?.handle;
  if (shared) {
    await page.goto(site+'/explore/entity/'+shared+'?lens=appears-in',{waitUntil:'domcontentloaded'});
    await toggle();
    const parents = branch(shared,'parents');
    await parents.locator('[data-id]').first().waitFor();
    const ids=await parents.locator('[data-id]').evaluateAll(rows=>rows.map(el=>el.dataset.id));
    assert.equal(ids.length,new Set(ids).size);
    assert.ok(ids.length>=2);
    await parents.locator('[data-id]').first().getByTitle('Show children').click();
    await branch(ids[0]).locator('[data-id="' + shared + '"]').first().waitFor();
    await close();
    console.log('Shared handle reached', ids.length, 'direct parents and returned via a child');
  }
  if (process.argv[3]) {
    const { intersection:m } = JSON.parse(await readFile(process.argv[3], 'utf8'));
    assert.ok(m?.operator && m?.expression && m?.sourceClaims.length>=2);
    await page.goto(site+'/explore/entity/'+m.expression+'?lens=appears-in',{waitUntil:'domcontentloaded'});
    await toggle();
    const parents = branch(m.expression,'parents');
    for (const id of [...m.sourceClaims, m.operationClaim, m.resultClaim])
      await parents.locator('[data-id="'+id+'"]').first().waitFor();
    const openChild = async id => parents.locator('[data-id="'+id+'"]').first().getByTitle('Show children').first().click();
    await openChild(m.resultClaim);
    await branch(m.resultClaim).getByText('exact arithmetic result',{exact:false}).first().waitFor();
    await openChild(m.operationClaim);
    const operation = branch(m.operationClaim).locator('[data-id="'+m.operator+'"]').first();
    await operation.getByTitle('Show parents').first().click();
    const meanings = branch(m.operator,'parents');
    const required = new Set([m.dictionaryClaim,m.notationClaim]);
    const seen = new Set();
    while(required.size){
      await meanings.locator('[data-id]').first().waitFor();
      const ids=await meanings.locator('[data-id]').evaluateAll(rows=>rows.map(el=>el.dataset.id));
      assert.ok(!seen.has(ids[0]),'Operator parent page repeated');
      seen.add(ids[0]);
      ids.forEach(id=>required.delete(id));
      if(!required.size)break;
      const next=meanings.getByRole('button',{name:'Next parents',exact:true});
      assert.ok(await next.count() && await next.isEnabled(),'Missing testimony '+[...required].join(', '));
      await next.click();
      await meanings.locator('[data-id="'+ids[0]+'"]').first().waitFor({state:'detached'});
    }
    await close();
    console.log('Manuscript, calculation, notation and dictionary witnesses intersect at the same handles');
  }
  assert.deepEqual(faults,[]);
} catch (e) {
  console.error(e.message.slice(0,360), faults);
  console.error((await page.locator('main').innerText().catch(()=>'' )).slice(0,470));
  process.exitCode=1;
} finally {
  release();
  await browser.close();
}
