import { test, expect } from '@playwright/test';
import { stubApi } from './fixtures/api';

const id = 'a'.repeat(32);
test.beforeEach(async ({page}) => {
  await stubApi(page, {signedIn:true});
  await page.route('**/health/**',route => route.fulfill({json:{status:'ok'}}));
  await page.route('**/v1/capabilities',route => route.fulfill({json:{endpoints:{}}}));
});

test('developer read is explicit and rejects a mismatched subject', async ({page}) => {
  let reads = 0;
  await page.route('**/v1/explore/resolve?**', route => {
    reads++;
    return route.fulfill({json:{id_hex:id,label:'cloud',exists:true}});
  });
  await page.goto('/explore');
  await page.getByText('Try an API read').click();
  const run = page.getByRole('button',{name:'Run read'});
  await expect(run).toBeVisible();
  expect(reads).toBe(0);
  await run.click();
  await expect(page.getByText('Inspect cloud')).toBeVisible();
  expect(reads).toBe(1);
  await page.route('**/v1/explore/entities/*/preview',route => route.fulfill({json:{id_hex:'b'.repeat(32)}}));
  await page.getByRole('textbox',{name:'Reference or entity ID'}).fill(id);
  await run.click();
  await expect(page.getByText(/response identity does not match/)).toBeVisible();
  await expect(page.getByText('Download response JSON')).toHaveCount(0);
});

test('saved source filters omit secrets and survive reload for this account', async ({page}) => {
  await page.goto('/explore/sources?sources=wordnet&stage=a&stage=b&token=secret');
  await page.getByText('Save view in this tab').click();
  await page.goto('/explore');
  await page.reload();
  const resume = page.getByText('Resume saved view');
  await expect(resume).toHaveAttribute('href','/explore/sources?sources=wordnet&stage=a&stage=b');
  await resume.click();
  await expect(page.getByText('Saved in this tab',{exact:true})).toBeVisible();
  await page.getByText('Forget saved view').click();
  await expect(page.getByText('Save view in this tab')).toBeVisible();
});

test('exact subject reaches an editable question and returns without execution', async ({page}) => {
  let turns = 0;
  await page.route('**/v1/chat/completions',route => { turns++; return route.abort(); });
  await page.route(url => url.pathname === '/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
    id_hex:id,label:'255',exists:true,physicalities:[{type:1,n_constituents:3},{type:2,n_constituents:3}],
    constituents:[{ordinal:1,child_label:'5',child_id_hex:'b'.repeat(32),run_length:2}],
    consensus_out:[],consensus_in:[],salient_facts:[],senses:[],evidence:[],
  }}}));
  await page.goto('/explore/entity/'+id);
  await page.getByText('Physicalities and ordered parts').click();
  await expect(page.getByText(/Type 2/)).toBeVisible();
  await expect(page.getByText(/× 2/)).toBeVisible();
  await page.getByRole('button',{name:'Ask about it'}).click();
  await expect(page.getByPlaceholder('Ask about anything the witnesses attest to…')).toHaveValue(new RegExp(id));
  await page.getByText('Return to subject').click();
  await expect(page).toHaveURL(new RegExp('/explore/entity/'+id));
  await expect(page.getByRole('button',{name:'Ask about it'})).toBeFocused();
  const api = page.getByText('API read & JSON');
  await api.click();
  await page.getByLabel('Include physicalities, claims, and evidence').check();
  await page.getByText('Run read').click();
  const download = page.waitForEvent('download');
  await page.getByText('Download response JSON').click();
  const file = await download;
  const record = JSON.parse(await (await import('node:fs/promises')).readFile(await file.path(),'utf8'));
  expect(record.id_hex).toBe(id);
  expect(record.physicalities).toHaveLength(2);
  await page.getByText('Return to subject').click();
  await expect(api).toBeFocused();
  expect(turns).toBe(0);
});

test('reversed paths with equal centroids keep their IDs and swap direction on mobile', async ({page}) => {
  await page.setViewportSize({width:390,height:840});
  const other = 'b'.repeat(32);
  const side = (key: string) => ({
    entity_id_hex:key, reference:key, label:key === id ? 'ab' : 'ba', exists:true, tier:1,
    points:(key === id ? [1,-1] : [-1,1]).map((x,i) => ({x,y:0,z:0,m:0,ordinal:i+1})),
  });
  await page.route('**/v1/explore/shape?**', route => {
    const params = new URL(route.request().url()).searchParams;
    return route.fulfill({json:{x:side(params.get('x')!),y:side(params.get('y')!),hausdorff_distance:0}});
  });
  await page.goto('/explore/shape?x='+id+'&y='+other);
  await expect(page.getByText('ab vs ba',{exact:true})).toBeVisible();
  await expect(page.getByText('Hausdorff 0.00000')).toBeVisible();
  await page.getByText('Swap subjects').click();
  await expect(page.getByText('ba vs ab',{exact:true})).toBeVisible();
  await expect(page.getByRole('link',{name:'Open entity'}).first()).toHaveAttribute('href','/explore/entity/'+other);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});

test('a fresh read sees changed data and a changed capability without a page reload', async ({ page }) => {
  let live = false;
  let label = 'initial';
  await page.route('**/v1/capabilities',route => route.fulfill({json:{endpoints:{entity_facets:{status:live ? 'live' : 'absent'}}}}));
  await page.route(url => url.pathname === '/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
    id_hex:id,label,exists:false,physicalities:[],constituents:[],consensus_out:[],consensus_in:[],salient_facts:[],senses:[],
  }}}));
  await page.route('**/v1/entities/'+id,route => route.fulfill({json:{ref:{id,label:'contract',tier:0},exists:false,size:0}}));
  await page.goto('/explore/entity/'+id);
  await expect(page.getByRole('heading',{level:1,name:'initial'})).toBeVisible();
  for (const next of ['changed','contract']) {
    await page.getByRole('link',{name:'API read & JSON'}).click();
    await expect(page.getByText('Run read')).toBeVisible();
    label = 'changed';
    live = next === 'contract';
    await page.goBack();
    await expect(page.getByRole('heading',{level:1,name:next})).toBeVisible();
  }
});

test('same child in two parents retains role, tier, logical runs and exact Ask context', async ({page}) => {
  const left = 'b'.repeat(32), right = 'c'.repeat(32);
  const parentReads: string[] = [];
  await page.route('**/v1/explore/entities/*', route => {
    const key = new URL(route.request().url()).pathname.split('/').pop()!;
    if (key !== id) parentReads.push(key);
    const entity = {
      id_hex:key,label:key === id ? '255' : key, exists:true,
      physicalities:[{tier:key === left ? 2 : 4, n_constituents:4}],
      constituents:key === id ? [] : [
        {ordinal:1, child_id_hex:id, run_length:2, flags:2 + (key === left ? 4 : 3) * 2 ** 30 + 7 * 2 ** 35},
        {ordinal:2, child_id_hex:'d'.repeat(32), run_length:1, flags:1},
        {ordinal:3, child_id_hex:id, run_length:1, flags:1},
      ],
    };
    return route.fulfill({json:{entity}});
  });
  await page.route('**/v1/explore/entities/*/containers?**',route => route.fulfill({json:{containers:{
    id_hex:id, total_count:2, containers:[left,right].map((key,i) => ({
      entity_id_hex:key,entity_label:'parent '+i,tier:2+i*2,hops:1,
    })),
  }}}));
  await page.goto('/explore/entity/'+id+'?lens=appears-in');
  const buttons = page.getByText('Inspect positions',{exact:true});
  await expect(buttons).toHaveCount(2);
  expect(parentReads).toEqual([]);
  await buttons.first().click();
  await expect(page.getByText(/logical position 1–2 · role metadata · recorded position 7/)).toBeVisible();
  await expect(page.getByText(/logical position 4 · role unspecified/)).toBeVisible();
  await buttons.first().click();
  await expect(page.getByText(/logical position 1–2 · role tuple/)).toBeVisible();
  await expect(page.getByText('Parent tier 4')).toBeVisible();
  expect(parentReads).toEqual([left,right]);
  await page.getByText('Ask about this occurrence').last().click();
  await expect(page.getByPlaceholder('Ask about anything the witnesses attest to…')).toHaveValue(new RegExp(id+'.*'+right+'.*vertex 3'));
});

test('parent paging survives Ask and browser history', async ({page}) => {
  await page.route(url => url.pathname === '/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
    id_hex:id,label:'255',exists:true,physicalities:[],constituents:[],
  }}}));
  await page.route('**/v1/explore/entities/*/containers?**', route => {
    const offset = Number(new URL(route.request().url()).searchParams.get('offset'));
    return route.fulfill({json:{containers:{id_hex:id, total_count:51, offset,
      containers:Array.from({length:Math.min(50,51-offset)},(_,i) => ({
        entity_id_hex:(1+offset+i).toString(16).padStart(32,'0'),entity_label:'Context '+(offset+i),tier:2,hops:1,
      })),
    }}});
  });
  await page.goto('/explore/entity/'+id+'?lens=appears-in');
  await page.getByRole('button',{name:'Next',exact:true}).click();
  await expect(page.getByText('Context 50',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Ask about it'}).click();
  await page.getByText('Return to subject').click();
  await expect(page.getByText('Context 50',{exact:true})).toBeVisible();
  await page.goBack();
  await expect(page.getByText('Context 0',{exact:true})).toBeVisible();
});

test('neighbor distances distinguish zero and absent measurements', async ({page}) => {
  await page.route(url => url.pathname === '/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
    id_hex:id,label:'255',exists:true,physicalities:[],constituents:[],
  }}}));
  await page.route('**/v1/explore/entities/*/neighbors?**', route => route.fulfill({json:{neighbors:{
    id_hex:id,structural:[{neighbor_id_hex:'b'.repeat(32),neighbor:'552',geodesic:0,frechet:null},
      {neighbor_id_hex:'c'.repeat(32),neighbor:'525',geodesic:null,frechet:0}],
  }}}));
  await page.goto('/explore/entity/'+id+'?lens=shape');
  await expect(page.getByText(/Geodesic 0 · Fréchet unavailable/)).toBeVisible();
  await expect(page.getByText(/Geodesic unavailable · Fréchet 0/)).toBeVisible();
});

test('graph uses returned limits and exports directed links', async ({page}) => {
  const peer = 'b'.repeat(32);
  await page.route(url => url.pathname === '/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
    id_hex:id,label:'255',exists:true,physicalities:[],constituents:[], consensus_in:[], consensus_out:[],
  }}}));
  await page.route('**/v1/explore/entities/*/graph?**',route => route.fulfill({json:{graph:{
    id_hex:id,label:'255',hops:2,fanout:5,max_nodes:32,truncated:true,
    nodes:[{id_hex:id,label:'255',hop:0},{id_hex:peer,label:'pixel',hop:1}],
    edges:[{source_id_hex:id,target_id_hex:peer,type:'example',hop:1,witnesses:1,eff_mu:0.75}],
  }}}));
  await page.goto('/explore/entity/'+id+'?lens=graph');
  await expect(page.getByText(/Hop limit 2 · fanout 5 · capacity 32 · Partial graph returned/).first()).toBeVisible();
  await page.getByText('Inspect and export returned links').click();
  const table = page.getByRole('table',{name:/Graph links/});
  await expect(table.getByRole('button',{name:peer})).toBeVisible();
  await expect(table.getByRole('button',{name:id})).toBeVisible();
});

test('comparison keeps same-label subjects distinct through swap, saved view and evidence', async ({page}) => {
  const other = 'e'.repeat(32);
  const pairs: string[][] = [];
  const side = (id:string) => ({id,label:'bank',record:{},top_facts:[]});
  await page.route('**/v1/explore/matchup?**',route => {
    const params = new URL(route.request().url()).searchParams;
    const reversed = params.get('x') === other;
    return route.fulfill({json:{x:side(reversed ? other : id), y:side(reversed ? id : other), tape:[]}});
  });
  await page.route('**/v1/explore/lexicon?**',route => {
    const params = new URL(route.request().url()).searchParams;
    pairs.push([params.get('x')!,params.get('y')!]);
    return route.fulfill({json:{connections:[],readings:[]}});
  });
  await page.goto('/explore/matchup/bank/Bank');
  await page.getByText('Save view in this tab').click();
  await expect.poll(()=>pairs.at(-1)).toEqual([id,other]);
  await page.getByText('Swap subjects').click();
  await expect.poll(()=>pairs.at(-1)).toEqual([other,id]);
  await expect(page.getByText('Compare these shapes')).toHaveAttribute('href','/explore/shape?x='+other+'&y='+id);
  await page.getByText('Resume saved view').click();
  await expect(page).toHaveURL(/matchup\/bank\/Bank$/);
  await expect.poll(()=>pairs.at(-1)).toEqual([id,other]);
});

test('two physicalities of one parent restart positions and carry the selected tier to Ask', async ({page}) => {
  const parent = 'f'.repeat(32);
  const vertex = (ordinal:number, child_id_hex:string, run_length:number) => ({
    ordinal,child_id_hex,run_length,flags:run_length,child_label:child_id_hex === id ? '255':'sample',
  });
  const paths = [
    {tier:2,n_constituents:3,vertices:[vertex(1,id,2),vertex(2,parent.slice(1)+'0',1)]},
    {tier:6,n_constituents:3,vertices:[vertex(1,parent.slice(1)+'0',2),vertex(2,id,1)]},
  ];
  await page.route('**/v1/explore/entities/*',route => {
    const key = new URL(route.request().url()).pathname.split('/').pop();
    return route.fulfill({json:{entity:{id_hex:key,label:'subject',exists:true,
      physicalities:key === parent ? paths : [],constituents:[],consensus_in:[],consensus_out:[],
    }}});
  });
  await page.route('**/v1/explore/entities/*/containers?**',route => route.fulfill({json:{containers:{
    id_hex:id,total_count:1,containers:[{entity_id_hex:parent,entity_label:'two paths',hops:1}],
  }}}));
  await page.goto('/explore/entity/'+id+'?lens=appears-in');
  await page.getByText('Inspect positions').click();
  await expect(page.getByText('Parent tier 2').locator('..')).toContainText('vertex 1 · logical position 1–2');
  const second = page.getByText('Parent tier 6').locator('..');
  await expect(second).toContainText('vertex 2 · logical position 3');
  const href = await second.getByText('Download occurrence JSON').getAttribute('href');
  expect(JSON.parse(decodeURIComponent(href!.split(',')[1]))).toMatchObject({parent,child:id,tier:6,vertex:2,start:3,end:3});
  await second.getByText('Ask about this occurrence').click();
  await expect(page.getByPlaceholder('Ask about anything the witnesses attest to…')).toHaveValue(/tier 6 at vertex 2/);
  await page.getByText('Return to subject').click();
  await expect(page.getByText('Inspect positions')).toBeFocused();
  await page.goto('/explore/entity/'+parent+'?lens=made-of');
  await expect(page.getByText('Tier 6 · Vertex 2',{exact:true})).toBeVisible();
});

for (const width of [320,720]) test('navigation and inspector release keyboard focus at '+width, async ({page}) => {
  await page.setViewportSize({width,height:450});
  await page.goto('/explore');
  const trigger = page.getByRole('button',{name:'Open navigation'});
  await trigger.press('Enter');
  await expect(page.getByRole('button',{name:'Close navigation'})).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(trigger).toBeFocused();
  await page.goto('/explore?peek='+id);
  const panel = page.locator('[data-inspector]');
  await expect(panel).toBeFocused();
  await page.keyboard.press('Control+k');
  await expect(page.getByRole('dialog',{name:'Search and go to'}).getByRole('combobox')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel).toHaveCount(0);
  await expect(trigger).toBeVisible();
});

test('expired views cannot navigate even from a long-lived tab', async ({page}) => {
  const now = Date.now();
  await page.clock.setFixedTime(now);
  await page.goto('/explore/sources?epoch=7&world=one&world=two');
  await page.getByText('Save view in this tab').click();
  await page.goto('/explore');
  const resume = page.getByText('Resume saved view');
  await expect(resume).toHaveAttribute('href','/explore/sources?epoch=7&world=one&world=two');
  await page.clock.setFixedTime(now+86400001);
  await resume.click();
  await expect(page.getByText('Saved view expired or unavailable.')).toBeVisible();
  await expect(page).toHaveURL(/\/explore$/);
});

test('package access is explicit and scoped chat never retries a refusal without scope', async ({page}) => {
  let granted = true;
  const scopes:unknown[] = [];
  await page.route('**/v1/authority/packages',route => route.fulfill({json:{tenant:'test',include_all:true,packages:[
    {package_id:'lexical',display_name:'Lexical',visibility:'private',min_trust:0.8,granted,witness_ids:[id],updated_at:'2026-12-01T00:00:00Z'},
    {package_id:'private-other',display_name:'Other',visibility:'private',min_trust:0.8,granted:false,witness_ids:['b'.repeat(32)],updated_at:'2026-12-01T00:00:00Z'},
  ]}}));
  await page.route('**/v1/chat/completions',route => {
    scopes.push(route.request().postDataJSON().scope);
    return route.fulfill({status:403,json:{error:{message:'Package access revoked'}}});
  });
  await page.goto('/data');
  await page.getByText('Check access',{exact:true}).click();
  await expect(page.getByText('No workspace access',{exact:false})).toBeVisible();
  await expect(page.getByText('Start new chat with Other')).toHaveCount(0);
  await page.getByText('Start new chat with Lexical').click();
  granted = false;
  await page.getByPlaceholder('Ask about anything the witnesses attest to…').fill('Define cloud');
  await page.getByRole('button',{name:'Send',exact:true}).click();
  await expect(page.getByText(/Package access revoked/).first()).toBeVisible();
  expect(scopes).toEqual(['lexical']);
  await page.getByRole('link',{name:'My data',exact:true}).click();
  await page.getByText('Check access',{exact:true}).click();
  await expect(page.getByText(/No workspace access/)).toHaveCount(2);
  await expect(page.getByText('Start new chat with Lexical')).toHaveCount(0);
});
