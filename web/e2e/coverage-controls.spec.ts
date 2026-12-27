import { test, expect, type Page } from '@playwright/test';
import { stubApi } from './fixtures/api';

const runId = '12345678-abcd-4000-8000-123456789012';
const hex = (n: number) => n.toString(16).padStart(32, '0');

async function platformReader(page: Page) {
  await stubApi(page, { signedIn: true });
  await page.route('**/v1/auth/me', r => r.fulfill({json:{authenticated:true,user:{id:'reader',tenantId:'shared'},providers:[]}}));
  await page.route('**/v1/access', r => r.fulfill({ json: { authenticated: true,
    workspace: { tenantId: 'shared', role: 'member' }, platform: { permissions: ['platform.read'] }, roles: [] } }));
}

test('Highway pages use exact offsets and survive a failed sibling and Back', async ({page}) => {
  await stubApi(page);
  await page.route('**/v1/explore/highway?**', route => {
    const q = new URL(route.request().url()).searchParams;
    const offset = Number(q.get('offset')), limit = Number(q.get('limit'));
    const members = Array.from({length: Math.max(0, Math.min(limit, 61 - offset))}, (_, i) => ({
      entity_id_hex: hex(1+offset+i), entity_label: 'anchor '+(1+offset+i), present: true, claim_count: 4,
    }));
    return route.fulfill({json:{division:'ili',offset,limit,slot_count:offset>61?0:61,members}});
  });
  await page.goto('/explore/highway/ili');
  const nav = page.getByRole('navigation',{name:'Anchor pages'});
  await expect(nav).toContainText('Slots 1–30 of 61');
  await nav.getByText('Next').click();
  await expect(page.getByText('anchor 31',{exact:true})).toBeVisible();
  await nav.getByText('Last').click();
  await expect(nav).toContainText('Slots 61–61 of 61');
  await expect(nav.getByText('Next')).toBeDisabled();
  await page.goBack();
  await expect(nav).toContainText('Slots 31–60 of 61');
  await page.setViewportSize({width:390,height:844});
  await page.goto('/explore/highway/ili?offset=9000');
  await expect(nav).toContainText('No slots at this offset');
  await nav.getByRole('button',{name:'First',exact:true}).click();
  await expect(nav).toContainText('Slots 1–30 of 61');
});

test('bounded Developers JSON is readable without moving the contract catalog off the page', async ({page}) => {
  await stubApi(page,{signedIn:true});
  const payload = {id_hex:hex(45),label:'sample',items:Array.from({length:2500},(_,i) => 'item '+i)};
  await page.route('**/v1/explore/resolve?**',r=>r.fulfill({json:payload}));
  await page.goto('/developers');
  await page.getByRole('button',{name:'Run read'}).click();
  const summary = page.locator('summary').filter({hasText:'Response JSON'});
  await expect(summary).toBeVisible();
  await summary.click();
  const preview = page.getByLabel('Response JSON',{exact:true});
  await expect(preview).toBeVisible();
  expect(await preview.evaluate(el=>el.scrollHeight>el.clientHeight && el.clientHeight<window.innerHeight/2)).toBe(true);
  expect(JSON.parse(await preview.innerText())).toEqual(payload);
  await page.getByRole('button',{name:'Expand Read response'}).click();
  await page.keyboard.press('Escape');
  await expect(page.getByText('Load HTTP catalog')).toBeVisible();
  const download = page.waitForEvent('download');
  await page.getByText('Download response JSON').click();
  const body = await (await download).createReadStream();
  const parts: Buffer[] = [];
  for await (const part of body) parts.push(part);
  expect(JSON.parse(Buffer.concat(parts).toString())).toEqual(payload);
});

test('a ranked sample exposes the later bands independently of global rank paging', async ({page})=>{
  await stubApi(page);
  const bands=Array.from({length:3},(_,b)=>({band:b+1,name:'group_'+b,
    rows:Array.from({length:10},(_,i)=>({subject_id:hex(b*10+i),subject:'subject '+(b*10+i),
      object_id:hex(71),object:'object',relation:'role',eff_mu:20,witnesses:2})),
    claims:Array.from({length:6},(_,i)=>({claim_id:hex(50+b*6+i),confidence:0.75,witnesses:2,
      parts:[{id:hex(30+b*6+i),label:'part '+(b*6+i),run:1}]}))}));
  await page.route('**/v1/query/leaders/home',r=>r.fulfill({json:{bands}}));
  await page.goto('/explore');
  const area = page.getByRole('region',{name:'Consensus leaderboards'});
  await expect(area.getByText(/30 edges and 18 claims/)).toBeVisible();
  await expect(area.getByText('subject 29',{exact:true})).toBeVisible();
  await expect(area.getByText('part 17',{exact:true})).toBeVisible();
});

test('search distinguishes frontier exhaustion, filters and a failed method',async({page})=>{
  await stubApi(page);
  await page.route('**/v1/query/shapes',r=>r.fulfill({json:{shapes:[]}}));
  await page.route('**/v1/explore/browse?**',r=>{
    const q = new URL(r.request().url()).searchParams;
    if (r.request().url().includes('failed')) return r.fulfill({status:503,json:{error:{message:'Unavailable'}}});
    const offset=Number(q.get('offset')||0);
    return r.fulfill({json:{receipt:{candidate_capacity:32768,candidate_truncated:true,matched_entities:151,offset,limit:50},
      hits:[{id_hex:hex(2),label:'sample',tier:1,type:'person',match_kind:'exact',witnesses:1}]}});
  });
  await page.goto('/explore?q=sample&offset=50&capacity=32768&type=missing');
  await expect(page.getByText(/maximum search capacity/)).toBeVisible();
  await expect(page.getByText(/No loaded rows match/)).toBeVisible();
  await expect(page.getByText('Next entities ›')).toBeEnabled();
  await page.goto('/explore?q=failed');
  await expect(page.getByText(/Search incomplete/)).toBeVisible();
  await expect(page.getByText(/Nothing recorded matches/)).toHaveCount(0);
});

test('Activity distinguishes an exact boundary from a partial snapshot without sending signals', async ({page})=>{
  await platformReader(page);
  const calls:string[]=[];
  let population=499;
  await page.route('**/v1/op',r=>{
    const {name,max_rows}=r.request().postDataJSON();
    calls.push(name);
    const rows=Array.from({length:Math.min(population,max_rows)},(_,i)=>({pid:i+1,state:'idle',query_seconds:null}));
    return r.fulfill({json:{name,rows,truncated_at:population>max_rows?max_rows:null}});
  });
  await page.goto('/operator?section=activity');
  await expect(page.getByText('Activity — 499 backends',{exact:true})).toBeVisible();
  await page.getByLabel('Live refresh',{exact:true}).click();
  population=500;
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByText('Activity — 500 backends',{exact:true})).toBeVisible();
  population=501;
  await page.getByRole('button',{name:'Refresh',exact:true}).click();
  await expect(page.getByText(/500 backends shown · partial/)).toBeVisible();
  await page.getByText('Show more backends').click();
  await expect(page.getByText('Activity — 501 backends',{exact:true})).toBeVisible();
  expect(new Set(calls)).toEqual(new Set(['ops.activity']));
});

test('column picker stays bounded and event windows retain their exact bigint boundaries',async({page})=>{
  await platformReader(page);
  const run={run_id:runId,source_name:'sample',status:'completed',started_at:'2026-01-01T00:00:00Z',
    ...Object.fromEntries(Array.from({length:54},(_,i)=>['metric_'+i,i]))};
  await page.route('**/v1/admin/ingest/runs?**',r=>r.fulfill({json:{rows:[run]}}));
  const start=9007199254740993n;
  const events=Array.from({length:251},(_,i)=>({event_id_text:String(start+BigInt(i)),
    run_id:runId,occurred_at:'2026-01-01T00:01:00Z',level:i===250?'error':'info',
    event_kind:'record',message:'event '+(i+1)}));
  const seen:string[]=[];
  await page.route('**/v1/admin/ingest/runs/*/events?**',r=>{
    const q=new URL(r.request().url()).searchParams;
    seen.push(q.toString());
    const reverse=q.has('latest')||q.has('before');
    const matching=events.filter(e=>(!q.has('level')||e.level===q.get('level')) &&
      (!q.has('after')||BigInt(e.event_id_text)>BigInt(q.get('after')!)) &&
      (!q.has('before')||BigInt(e.event_id_text)<BigInt(q.get('before')!)));
    const rows=(reverse?matching.reverse():matching).slice(0,Number(q.get('limit')));
    return r.fulfill({json:{rows,before:(reverse?matching.length>rows.length:q.has('after'))?rows[0].event_id_text:null,
      after:(reverse?q.has('before'):matching.length>rows.length)?rows.at(-1)!.event_id_text:null}});
  });
  await page.goto('/operator?section=ingest');
  const area=page.getByRole('region',{name:'Ingestion receipts',exact:true});
  const menu=area.locator('summary').filter({hasText:'Columns ('});
  await expect(menu).toBeVisible();
  for (const width of [1440,390,720]) {
    await page.setViewportSize({width,height:820});
    await menu.click();
    const find=area.getByRole('searchbox',{name:'Find columns'});
    await expect(find).toBeVisible();
    expect(await menu.evaluate(el=>el.parentElement!.clientHeight)).toBeLessThan(410);
    await find.fill('metric_53');
    await area.getByRole('checkbox',{name:'metric_53'}).check();
    await expect(area.getByRole('button',{name:'Sort by metric_53'})).toBeVisible();
    await area.getByText('Restore defaults').click();
    await expect(area.getByRole('button',{name:'Sort by metric_53'})).toHaveCount(0);
    await find.focus();
    await page.keyboard.press('Escape');
    await expect(menu).toBeFocused();
  }
  await page.goto('/operator?section=ingest&run='+runId);
  await expect(page.getByText('event 251',{exact:true})).toBeVisible();
  await page.getByText('First events',{exact:true}).click();
  await expect(page.getByText('event 1',{exact:true})).toBeVisible();
  await page.getByText('Newer events',{exact:true}).click();
  await expect(page.getByText('event 251',{exact:true})).toBeVisible();
  expect(seen.at(-1)).toContain('after='+String(start+249n));
  await page.getByText('Older events',{exact:true}).click();
  await expect(page.getByText('event 250',{exact:true})).toBeVisible();
  await page.getByRole('combobox',{name:'Level',exact:true}).selectOption('error');
  await expect(page.getByText('event 251',{exact:true})).toBeVisible();
  expect(seen.at(-1)).toContain('level=error');
  expect(seen.at(-1)).not.toMatch(/before=|after=/);
});

test('source receipts and console signatures survive switching sections without execution', async ({page})=>{
  await platformReader(page);
  await page.route('**/v1/access', r=>r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'member'},
    platform:{permissions:['platform.read','platform.maintain','ingestion.manage']},roles:[]}}));
  const id = hex(42);
  const writes:string[]=[];
  await page.route('**/v1/ops/**',r=>{
    if (r.request().method() !== 'GET') writes.push(r.request().url());
    return r.fulfill({json:{operations:[{name:'laplace_salience',args:'id text',kind:'function',parameters:[],writable:true}], truncated_at:null}});
  });
  await page.route('**/v1/admin/ingest/runs?**',r=>{
    const q = new URL(r.request().url()).searchParams;
    return r.fulfill({json:{rows:q.get('source_id')===id ? [{source_id:id,source_name:'Same name',run_id:runId,
      status:'completed',started_at:'2026-01-01T00:00:00Z'}] : []}});
  });
  await page.goto('/operator?section=ingest&source_id='+id);
  const receipts = page.getByRole('group',{name:'Source receipts'});
  await expect(receipts).toBeFocused();
  await expect(receipts).toContainText('1 matching run');
  await expect(page.getByText('New ingestion run',{exact:true})).toHaveCount(0);
  await expect(page.getByRole('button',{name:'Clear history'})).toHaveCount(0);
  const nav = page.getByRole('navigation',{name:'Administration sections'});
  await nav.getByText('Operation console').click();
  await expect(page).not.toHaveURL(/source_id/);
  const find = page.getByRole('textbox',{name:'Find operations'});
  await find.fill('salience');
  await page.getByRole('button',{name:'Search catalog'}).click();
  await page.getByRole('button',{name:/laplace_salience/}).click();
  const signature = page.getByText('Installed signature and return type');
  await expect(signature).toBeVisible();
  await nav.getByText('Ingestion',{exact:true}).click();
  await expect(receipts).toContainText('1 matching run');
  await expect(page).not.toHaveURL(/signature/);
  await nav.getByText('Operation console').click();
  await expect(find).toHaveValue('salience');
  await expect(signature).toBeVisible();
  await page.reload();
  await expect(signature).toBeVisible();
  expect(writes).toEqual([]);
});

test('a failed walk has no zero-strand conclusion and retries the same bounds',async ({page})=>{
  const subject=hex(78);
  await stubApi(page);
  const urls:string[]=[];
  let succeeds=false;
  await page.route('**/v1/explore/entities/*/graph?**',r=>{
    urls.push(r.request().url());
    if(!succeeds) return r.fulfill({status:504,json:{error:{message:'Walk timeout'}}});
    return r.fulfill({json:{graph:{id_hex:subject,label:'Example',hops:8,fanout:8,max_nodes:2048,
      nodes:[{id_hex:subject,label:'Example',hop:0}],edges:[],truncated:false}}});
  });
  await page.goto('/explore/entity/'+subject+'?lens=graph&hops=8&fanout=8&max_nodes=2048');
  await expect(page.getByText(/Walk failed/).first()).toBeInViewport();
  await expect(page.getByText(/0 strands|expand to walk further/)).toHaveCount(0);
  await expect(page.getByText(/Requested 8 hops · fanout 8 · 2048 nodes/)).toBeVisible();
  succeeds=true;
  const before=urls.length;
  await page.getByRole('button',{name:'Retry same walk'}).click();
  await expect(page.getByRole('status').filter({hasText:'Within reported limits'})).toBeVisible();
  expect(urls.slice(before)).toEqual([urls[0]]);
  succeeds=false;
  await expect(page.getByText(/0 strands/)).toBeVisible();
  await page.getByRole('button',{name:'Walk again'}).click();
  await expect(page.getByText(/Previous walk/)).toContainText('capacity 2048');
});

test('three-hop container pages retain the last result on error and restore it on Back',async ({page})=>{
  await stubApi(page,{signedIn:true});
  const id=hex(42);
  const entity={id_hex:id,label:'Sample',exists:true,physicalities:[],constituents:[], consensus_in:[], consensus_out:[],evidence:[]};
  await page.route('**/v1/billing/plans',r=>r.fulfill({json:{billing_enforced:false,data:[]}}));
  await page.route(url=>url.pathname==='/v1/explore/entities/'+id, r=>r.fulfill({json:{entity}}));
  let fail=true;
  await page.route('**/v1/explore/entities/*/containers?**',r=>{
    const q=new URL(r.request().url()).searchParams;
    const offset=Number(q.get('offset'));
    expect(q.get('max_hops')).toBe('3');
    if(offset && fail) { fail=false; return r.fulfill({status:504,json:{error:{message:'Container read failed'}}}); }
    return r.fulfill({json:{containers:{id_hex:id,total_count:51,offset,containers:
      Array.from({length:Math.min(50,51-offset)},(_,i)=>({entity_id_hex:hex(100+i+offset),
        entity_label:'Item '+(1+i+offset),tier:2,hops:3}))}}});
  });
  await page.route('**/v1/explore/catalog?**',r=>r.fulfill({json:{sources:[]}}));
  await page.goto('/explore/sources?entity='+id+'&detail=structure');
  const nav=page.getByRole('navigation',{name:'Container pages'});
  await expect(page.getByText(/Rows 1–50 · 51 total/)).toBeVisible();
  await nav.getByRole('button',{name:'Next'}).click();
  await expect(page.getByText(/Could not load containers at offset 50/)).toBeVisible();
  await expect(page.getByText('Item 50',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Retry container page'}).click();
  await expect(page.getByText(/Rows 51–51 · 51 total/)).toBeVisible();
  await expect(nav.getByRole('button',{name:'Next'})).toBeDisabled();
  await page.goBack();
  await expect(page.getByText(/Rows 1–50 · 51 total/)).toBeVisible();
});
