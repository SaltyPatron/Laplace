import { test, expect, type Page } from '@playwright/test';
import { stubApi } from './fixtures/api';

for (const role of ['member', 'manager', 'operator', 'service']) {
  test(`platform links follow effective permissions for ${role}`, async ({page}) => {
    await stubApi(page);
    const operator = role === 'operator';
    const tenantId = 'shared';
    await page.route('**/v1/auth/me', route => route.fulfill({ json: {
      authenticated: true, providers: [], ...(role === 'service'
        ? { principal: { kind: 'api_key', tenantId, label: 'service' } }
        : { user: { id: role, tenantId, email: role + '@example.test' } }),
    }}));
    let reads = 0;
    await page.route('**/v1/access', route => {
      reads++;
      return route.fulfill({json: { authenticated: true, workspace: {tenantId, role: role === 'manager' ? 'admin' : 'member'},
        platform: {role: operator ? role : null, permissions: operator ? ['platform.read'] : []}, roles: [] }});
    });
    await page.goto('/operator?section=ops');
    await expect(page.getByText('Access needed', { exact: true })).toBeVisible();
    await expect(page.getByRole('link', {name:'Admin',exact:true})).toHaveCount(operator ? 1 : 0);
    await page.keyboard.press('Control+k');
    await expect(page.getByRole('dialog')).toBeVisible();
    await page.getByRole('dialog').getByRole('combobox').fill('Admin');
    await expect(page.getByRole('option',{ name: /^Admin\b/ })).toHaveCount(operator ? 1 : 0);
    expect(reads).toBe(1);
  });
}

for (const width of [390, 720, 1440]) {
  test(`original receipt, reload and inspector at ${width}px`, async ({ page }) => {
    await page.setViewportSize({width, height: 900});
    await stubApi(page, {signedIn:true});
    await page.route('**/v1/auth/me',route => route.fulfill({json:{
      authenticated:true,providers:[],user:{id:'member',tenantId:'shared',email:'member@example.test'},
    }}));
    await page.route('**/v1/auth/conversations',route => route.fulfill({json:{conversations:[]}}));
    const writes: string[] = [];
    page.on('request', request => {
      if (request.method() === 'POST' && new URL(request.url()).pathname.startsWith('/v1/')) writes.push(new URL(request.url()).pathname);
    });
    const proof = {session:'session-a', participant:'test', prompt_id:'a'.repeat(32), turn_id:'b'.repeat(32),
      response_id:'c'.repeat(32), ordinal:1, turns_before:0, witnessed:true, disposition:'complete',
      steps:[], trace:'summary', steps_origin:'summary_only', trace_origin:'formatted_summary'};
    await page.route('**/v1/chat/completions', route => route.fulfill({contentType:'text/event-stream',
      body: 'data: '+JSON.stringify({choices:[{index:0, delta:{content:'A rain cloud.'},finish_reason:null}]})+'\n\n'+
        'data: '+JSON.stringify({choices:[{index:0,delta:{},finish_reason:'stop'}],laplace:{forward_proof:proof}})+'\n\ndata: [DONE]\n\n'}));
    await page.goto('/chat');
    await page.getByPlaceholder('Ask about anything the witnesses attest to…').fill('define cloud');
    await page.getByRole('button',{name:'Send',exact:true}).click();
    await page.locator('summary').filter({hasText:'Turn summary'}).first().click();
    const before = [...writes];
    await page.getByText('Open original receipt').click();
    await expect(page.getByText(/No native steps/)).toBeVisible();
    await expect(page).toHaveURL(/session=session-a&turn_id=b{32}&response_id=c{32}/);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    await page.goBack();
    await page.goForward();
    await expect(page.getByText(/No native steps/)).toBeVisible();
    const reads: string[] = [];
    await page.route('**/v1/auth/conversations/receipts/**',route => {
      const session = new URL(route.request().url()).searchParams.get('session');
      reads.push(session ?? '');
      if (session === 'missing') return route.fulfill({status:404,json:{}});
      const second = session === 'session-b';
      return route.fulfill({json:{response:second?'A second answer.':'A rain cloud.',
        proof:{...proof,session:second?'session-b':'session-a',response_id:second?'d'.repeat(32):proof.response_id}}});
    });
    await page.reload();
    await expect(page.getByText('A rain cloud.',{exact:true})).toBeVisible();
    await expect(page.getByText(/No native steps/)).toBeVisible();
    const href = (session:string,response:string) => '/explore/walk?' + new URLSearchParams({
      session,turn_id:proof.turn_id,response_id:response.repeat(32),
    });
    await page.goto(href('session-b','d'));
    await expect(page.getByText('A second answer.',{exact:true})).toBeVisible();
    await page.goto(href('session-b','c'));
    await expect(page.getByText(/Original receipt unavailable/)).toBeVisible();
    await expect(page.getByText('A second answer.',{exact:true})).toHaveCount(0);
    await page.goto(href('missing','c'));
    await expect(page.getByText(/Original receipt unavailable/)).toBeVisible();
    expect(reads).toEqual(['session-a','session-b','session-b','missing']);
    expect(writes).toEqual(before);
    await page.goto('/explore?peek='+'a'.repeat(32));
    await expect(page.locator('[data-inspector]')).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    await page.keyboard.press('Escape');
    await expect(page.locator('[data-inspector]')).toHaveCount(0);
  });
}

test('same workspace identity change retires pending access, selections and chat', async ({page}) => {
  await stubApi(page, {signedIn:true});
  let release!: () => void;
  const wait = new Promise<void>(resolve => { release = resolve; });
  let calls = 0;
  await page.route('**/v1/access', async route => {
    const old = ++calls === 1;
    if (old) await wait;
    await route.fulfill({json:{authenticated:true, workspace:{tenantId:'test'},
      platform:{role:old ? 'operator' : null, permissions:old ? ['platform.read'] : []}}});
  });
  await page.goto('/operator');
  await expect.poll(() => calls).toBe(1);
  const after = await page.evaluate(async () => {
    const path = '/src/store.ts';
    const {useAppStore} = await import(path);
    const old = useAppStore.getState();
    old.setSession('previous');
    old.setQuoteId('previous-quote');
    old.setQuerySeed('private');
    old.pushMessage({role:'user',content:'private',provenance:[]});
    old.setAuth({id:'second',tenantId:'test',email:'second@example.test'},[]);
    const {session, messages, quoteId, querySeed} = useAppStore.getState();
    return {session,messages,quoteId,querySeed};
  });
  expect(after).toEqual({session:null,messages:[],quoteId:'',querySeed:null});
  await expect.poll(() => calls).toBe(2);
  release();
  await expect(page.getByText('Access needed', {exact:true})).toBeVisible();
  await expect(page.getByRole('link',{name:'Admin',exact:true})).toHaveCount(0);
});

async function comparisonSession(page:Page, sameResponse:boolean) {
  await stubApi(page, {signedIn:true});
  await page.route('**/v1/auth/me',route => route.fulfill({json:{
    authenticated:true,providers:[],user:{id:'member',tenantId:'shared',email:'member@example.test'},
  }}));
  const items = ['a','b'].map(x => ({turnId:x.repeat(32),responseId:(sameResponse?'c':x).repeat(32),recordedAt:'2026-10-10T01:01:01Z'}));
  await page.route('**/v1/access',r => r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'member'},platform:{permissions:[]},roles:[]}}));
  await page.route('**/v1/account',r => r.fulfill({json:{tenantId:'shared',workspaces:[]}}));
  let posts = 0;
  page.on('request',req => { if (req.method() === 'POST') posts++; });
  await page.route('**/v1/auth/conversations/receipts?**',r => r.fulfill({json:items}));
  return {items,posts:()=>posts};
}

test('two saved turns compare authority, firmware, measured zero and absent work without inference', async ({page}) => {
  const {items,posts} = await comparisonSession(page,true);
  for (const [index,item] of items.entries()) {
    await page.route('**/receipts/'+item.turnId+'/**',r => r.fulfill({json:{
      response:'cloud',proof:{witnessed:true,session:'test',prompt_id:'d'.repeat(32),turn_id:item.turnId,
        response_id:item.responseId,firmware:index?'second':'first',steps:[],work:{db_probes:index ? 21 : 0},
        authority_scope:{mode:'Witness allowlist',requested_scope:'lexical',min_trust:0.55}},
    }}));
  }
  await page.goto('/explore/walk?session=test');
  for (const item of items) await page.getByLabel('Compare turn '+item.turnId).check();
  await page.getByText('Compare saved turns').click();
  await expect(page.getByText(/Same prompt ID/)).toBeVisible();
  await expect(page.getByRole('row',{name:/Database probes/}).getByRole('cell')).toHaveText(['0','21']);
  await expect(page.getByRole('row',{name:/OODA rounds/}).getByRole('cell')).toHaveText(['Not recorded','Not recorded']);
  await expect(page.getByRole('row',{name:/Authority/})).toContainText('lexical');
  await expect(page.getByRole('row',{name:'Firmware first second'})).toBeVisible();
  expect(posts()).toBe(0);
});

test('compare native emissions and witness identities on a narrow screen without replay', async ({page}) => {
  await page.setViewportSize({width:320,height:720});
  const {items,posts} = await comparisonSession(page,false);
  for (const [index,item] of items.entries()) {
    await page.route('**/receipts/'+item.turnId+'/**',r => r.fulfill({json:{
      response:index?'cloud storm':'cloud',proof:{witnessed:true,session:'test',prompt_id:'d'.repeat(32),turn_id:item.turnId,
        response_id:item.responseId,firmware:index?'second':'first',ordinal:index+1,
        witness_shares:[{witness_id:'e'.repeat(32),label:'Lexicon',trust:0,share_bp:index?7000:10000},
          ...(index?[{witness_id:'f'.repeat(32),label:'Lexicon',trust:0.8,share_bp:3000}]:[])],
        steps_origin:'native',steps:[{step:1,id:'a'.repeat(32),text:'cloud',kind:'answers',confidence:index,continuity:0,grounds:0},
          ...(index?[{step:2,id:'b'.repeat(32),text:'storm',kind:'answers',confidence:0.5,continuity:0,grounds:1}]:[])],
        work:{db_probes:index ? 21 : 0,truncated:index,exhausted_reason:index ? 5 : 0},
        authority_scope:{mode:'Witness allowlist',requested_scope:'lexical',min_trust:0.55}},
    }}));
  }
  await page.goto('/explore/walk?session=test');
  for (const item of items) await page.getByLabel('Compare turn '+item.turnId).check();
  await page.getByText('Compare saved turns').click();
  await expect(page.getByText('Different response text')).toBeVisible();
  await expect(page.getByRole('row',{name:/Limit reached/}).getByRole('cell')).toHaveText(['None','Hops']);
  await expect(page.getByRole('row',{name:/Truncated/}).getByRole('cell')).toHaveText(['No','Yes']);
  await page.getByText('Witness shares · 2').click();
  await expect(page.getByText(/7000 bp.*both turns/)).toBeVisible();
  await expect(page.getByText(/3000 bp.*this turn only/)).toBeVisible();
  await page.getByText('First emission difference at position 2').click();
  await expect(page.getByText('No emission at this position.')).toBeVisible();
  await expect(page.getByText('storm',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Previous emission'}).click();
  await expect(page.getByText('Grounds 0 · continuity 0 · confidence 0')).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  expect(posts()).toBe(0);
});

for (const refused of [false,true]) test('claim feedback verifies the review and '+(refused?'keeps refusal visible':'shows observed standing'),async ({page}) => {
  const id = 'e'.repeat(32), actor = '8675db32-daa9-41a8-826f-9f8cd4387def';
  await stubApi(page,{signedIn:true});
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,providers:[],user:{id:actor,tenantId:'shared',email:'member@example.test'}}}));
  await page.route('**/v1/capabilities',r=>r.fulfill({json:{endpoints:{entity_facets:{status:'live'}}}}));
  const parts = ['subject','relation','object'].map((role,i)=>({id:String(i).repeat(32),role,run:1,label:['cloud','has','rain'][i]}));
  await page.route('**/v1/entities/'+id,r=>r.fulfill({json:{ref:{id,label:'claim',tier:2},exists:true,size:3,statement:{parts,matches:2,witnesses:2}}}));
  const calls:boolean[] = [];
  await page.route('**/v1/feedback',r=>{
    const body = r.request().postDataJSON();
    calls.push(body.preview);
    expect(body).toMatchObject({subject:'cloud',relation:'has',object:'rain',expected_claim_id:id,expected_participant:actor,expected_tenant:'shared',verdict:'refute'});
    if (refused && !body.preview) return r.fulfill({status:403,json:{error:{message:'Denied'}}});
    const before = {rating:1500,deviation:50,matches:2,confidence:0.4};
    return r.fulfill({json:{object:body.preview?'laplace.feedback.preview':'laplace.feedback',verdict:'refute',participant:actor,
      claim_id:id,subject:'cloud',relation:'has',claim_object:'rain',witness_id:'d'.repeat(32),standing_before:before,standing_after:body.preview?null:{...before,matches:3}}});
  });
  await page.goto('/explore/entity/'+id);
  await page.getByRole('button',{name:'Review dispute'}).click();
  await expect(page.getByText(/Before · Rating 1500/)).toBeVisible();
  expect(calls).toEqual([true]);
  await page.getByRole('button',{name:'Submit dispute'}).click();
  await expect(page.getByText(refused?/No matching receipt/:/After · Rating .*3 games/)).toBeVisible();
  await expect(page.getByText(/Feedback recorded/)).toHaveCount(refused?0:1);
  expect(calls).toEqual([true,false]);
});

test('separate exploration rejects unknown metrics and distinguishes predecessor from emission', async ({page})=>{
  await stubApi(page,{signedIn:true});
  let calls=0;
  const anchor = 'c'.repeat(32), entity = 'b'.repeat(32);
  const base = {step:1,entity_id_hex:entity,entity:'cloud',stride_used:2,ordered_context_count:4,
    support_anchor_id_hex:anchor,support_anchor:'weather',candidate_count:11,routing_round:2,sequence_occurrences:0,
    proposal_channel_count:1,exact_channel_count:0,covered_occurrences:2,support_sources:2,support_witnesses:17};
  await page.route('**/v1/explain/report',r=>r.fulfill({json:{
    trace_origin:++calls===1?undefined:'postgres_forward_trace',
    trace:[{...base,event:'route'},{...base,event:'emit',support_anchor_id_hex:entity}]}}));
  await page.goto('/explore/walk');
  const button=page.getByRole('button',{name:'Trace',exact:true});
  await button.click();
  await expect(page.getByText(/Step metrics are unavailable/)).toBeVisible();
  await expect(page.getByText(/11 candidates/)).toHaveCount(0);
  await button.click();
  await expect(page.getByText(/11 candidates/)).toHaveCount(2);
  await page.getByText('Inspect route and evidence').first().click();
  await expect(page.getByRole('link',{name:/Route predecessor/})).toHaveAttribute('href','/explore/entity/'+anchor);
  await expect(page.getByText(/17 witnesses/)).toHaveCount(0);
  expect(calls).toBe(2);
});

test('developer discovery closes its MCP session without executing tools',async ({page})=>{
  await stubApi(page,{signedIn:true});
  await page.route('**/openapi/v1.json',r=>r.fulfill({json:{info:{version:'v1'},paths:{'/v1/models':{get:{summary:'List models'}}}}}));
  const calls:string[]=[];
  await page.route('**/v1/mcp',r=>{
    const request=r.request();
    if(request.method()==='DELETE'){calls.push('close');return r.fulfill({status:204})}
    const {method,id}=request.postDataJSON();
    calls.push(method);
    if(method==='initialize') return r.fulfill({headers:{'Mcp-Session-Id':'private-session'},json:{id,result:{protocolVersion:'2025-06-18',serverInfo:{version:'1'}}}});
    expect(request.headers()['mcp-session-id']).toBe('private-session');
    if(method==='notifications/initialized') return r.fulfill({status:202});
    return r.fulfill({json:{id,result:{tools:[{name:'facts',description:'Facts',inputSchema:{type:'object'}}]}}});
  });
  await page.goto('/developers');
  await page.getByText('Load HTTP catalog').click();
  await expect(page.getByText('GET /v1/models')).toBeVisible();
  await page.getByRole('combobox',{name:'Catalog'}).selectOption('MCP');
  await page.getByText('Load MCP catalog').click();
  await expect(page.locator('summary').filter({hasText:'facts'})).toBeVisible();
  expect(calls).toEqual(['initialize','notifications/initialized','tools/list','close']);
  await expect(page.locator('body')).not.toContainText('private-session');
});

test('all arena mode URLs survive reload without starting a game',async ({page})=>{
  await stubApi(page,{signedIn:true});
  const requests:string[]=[];
  page.on('request',r=>{if(r.url().includes('/v1/arena/')) requests.push(r.url())});
  await page.goto('/arena');
  for(const mode of ['graphle','highway-race','provenance-detective','blind-matchup','combine']){
    const tab=page.locator('#arena-tab-'+mode.replaceAll('-','_'));
    await tab.click();
    await expect(page).toHaveURL(new RegExp('/arena/'+mode+'$'));
    await page.reload();
    await expect(tab).toHaveAttribute('aria-selected','true');
    await expect(page.getByRole('tabpanel')).toHaveCount(1);
  }
  expect(requests).toEqual([]);
});

test('event links omit private state and frozen events stop accepting changes',async ({page})=>{
  await stubApi(page,{signedIn:true});
  const id='9a496dc2-e711-4c70-90c8-7798a27b62f2';
  let host=true,frozen=false;
  await page.route('**/v1/competitions/formats',r=>r.fulfill({json:{formats:[],pairings:[],free_entrants:4}}));
  await page.route('**/v1/competitions/'+id,r=>r.fulfill({json:{id,title:'Cup',session:null,format:'round-robin',pairing:'random',status:'registration',entrants:[],matches:[],host,retention:{frozen,delete_on:null}}}));
  await page.goto('/events/'+id+'?private=1#section');
  await expect(page.getByLabel('Share this link')).toHaveValue(new RegExp('/events/'+id+'$'));
  host=false;
  await page.reload();
  await expect(page.getByRole('button',{name:'Register',exact:true})).toBeVisible();
  await expect(page.getByLabel('Share this link')).toHaveCount(0);
  frozen=true;
  await page.reload();
  await expect(page.getByText(/This event is read-only/)).toBeVisible();
  await expect(page.getByRole('button',{name:'Register',exact:true})).toHaveCount(0);
});

test('code shows native rows and rejects verification of a different candidate',async ({page})=>{
  await stubApi(page,{signedIn:true});
  const file='1'.repeat(32),unit='2'.repeat(32);
  await page.route('**/v1/code/search',r=>r.fulfill({json:{query_entity_id:'a'.repeat(32),indexed_files:1,indexed_chunks:1,rows:[
    {file_id:file,unit_id:unit,path:'demo/src/main.c',kind:'tier-2',language:'c',matched_key_count:3,word_overlap:0,frechet_distance:0.35,centroid_distance:0.1,snippet:'int main()'}
  ]}}));
  await page.route('**/v1/code/completions',r=>r.fulfill({json:{id:'run1',code:'sample',candidate_id:file,verified:true,attempts:[
    {attempt:1,candidate_id:unit,verified:true,tool:'cc',exit_code:0,tool_available:true}
  ]}}));
  await page.goto('/code');
  await page.getByLabel('Query',{exact:true}).fill('main');
  await page.getByText('Search code',{exact:true}).click();
  await expect(page.getByText('int main()')).toBeVisible();
  await expect(page.getByText(/Matched keys 3/)).toContainText('Word overlap 0');
  await expect(page.getByText('demo/src/main.c')).toBeVisible();
  await page.getByLabel('Code prompt / specification').fill('example');
  await page.getByText('Run Code OODA pass').click();
  await expect(page.getByText(/no matching successful attempt/)).toBeVisible();
});

test('external route review is invalidated by edits and dispatch requires a second action',async ({page})=>{
  await stubApi(page,{signedIn:true});
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,providers:[],user:{id:'admin',tenantId:'shared',email:'admin@example.test'}}}));
  await page.route('**/v1/access',r=>r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'owner'},platform:{permissions:['platform.maintain','platform.read']},roles:[]}}));
  await page.route('**/v1/admin/agents',r=>r.fulfill({json:{rows:[],searched:[]}}));
  await page.route('**/v1/admin/agents/config',r=>r.fulfill({json:{content:'{}'}}));
  let calls=0;
  await page.route('**/v1/admin/agents/ask',r=>{
    const body=r.request().postDataJSON();
    if(body.review) return r.fulfill({json:{review_id:'reviewed',workspace:'shared',provider:'fixture',model:'demo',destination:'https://example.invalid'}});
    expect(body.expected_review).toBe('reviewed');
    calls++;
    return r.fulfill({json:{provider:'fixture',model:'demo',reply:'sample',provider_ms:1,attempts:1}});
  });
  await page.goto('/operator?section=agents');
  await page.getByText('Review external request').click();
  await expect(page.getByText('Send to external provider')).toBeVisible();
  await page.getByRole('textbox',{name:'External prompt'}).fill('revised');
  await expect(page.getByText('Send to external provider')).toHaveCount(0);
  expect(calls).toBe(0);
  await page.getByText('Review external request').click();
  await page.getByText('Send to external provider').click();
  await expect(page.getByText(/External response/)).toBeVisible();
  expect(calls).toBe(1);
});

test('billing reconciles a single quote and separates partial and complete allocations',async ({page})=>{
  await stubApi(page,{signedIn:true});
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,providers:[],user:{id:'member',tenantId:'shared',email:'member@example.test'}}}));
  await page.route('**/v1/billing/usage',r=>r.fulfill({json:{tenant:'shared',total_amount_cents:1,entries:[{
    tenant:'shared',quoteId:'quote-1',serviceId:'recipe',units:1,amountCents:1}]}}));
  await page.route('**/v1/billing/quotes/quote-1',r=>r.fulfill({json:{tenant:'shared',quote_id:'quote-1',service_id:'recipe',units:1,amount_cents:1,currency:'usd',consumed:true,status:'paid'}}));
  await page.route('**/v1/billing/royalties',r=>r.fulfill({json:{tenant:'shared',total_royalty_cents:1,entries:[10000,4000].map((bp,i)=>({
    quote_id:'quote-'+(i+1),payer_tenant:'shared',service_id:'recipe',source_id:'a'.repeat(32),share_bp:bp,hit_count:1,royalty_cents:1-i
  }))}}));
  await page.goto('/billing');
  await page.getByText('quote-1',{exact:true}).click();
  await expect(page.getByText('One matching usage entry')).toBeVisible();
  await page.getByText('Load royalties ledger').click();
  await page.getByText('Reconcile visible shares by quote').click();
  await expect(page.getByText(/Visible shares balance/)).toContainText('quote-1');
  await expect(page.getByText(/Partial allocation/)).toContainText('quote-2');
});

test('receipt removal requires review and refuses a changed copy', async ({page}) => {
  await stubApi(page);
  const user = {id:'owner', tenantId:'shared',email:'owner@example.test'};
  const id = 'a'.repeat(32);
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,user,providers:[]}}));
  await page.route('**/v1/account',r=>r.fulfill({json:{userId:user.id,tenantId:user.tenantId,
    workspaces:[{tenantId:'shared',displayName:'Test',role:'owner'}],configuration:{},subscriptions:[]}}));
  await page.route('**/v1/auth/sessions',r=>r.fulfill({json:{sessions:[]}}));
  let removes = 0;
  await page.route('**/v1/account/receipts/*',r=>{
    const remove = r.request().url().endsWith('/remove');
    const body = r.request().postDataJSON();
    expect(body).toMatchObject({tenantId:'shared',userId:'owner',id,kind:'file'});
    if (remove) {
      expect(body.version).toBe('123');
      if (++removes === 1) return r.fulfill({status:409,json:{error:{message:'Receipt changed'}}});
    }
    return r.fulfill({json:{id,kind:'file',version:'123',recordedAt:'2026-12-01T00:00:00Z',removed:remove}});
  });
  await page.route('**/v1/content?limit=50',r=>r.fulfill({json:{source:'owner',items:[
    {file_id:id,label:'original.txt',bytes:12,tier:null},
  ]}}));
  await page.goto('/data');
  await page.getByRole('button',{name:'Review receipt removal'}).click();
  await expect(page).toHaveURL('/settings?section=security');
  await expect(page.getByLabel('File ID',{exact:true})).toHaveValue(id);
  const review = page.getByRole('button',{name:'Review receipt'});
  const remove = page.getByRole('button',{name:'Permanently remove receipt'});
  await review.click();
  await expect(remove).toBeVisible();
  expect(removes).toBe(0);
  await remove.click();
  await expect(review).toBeEnabled();
  await review.click();
  await remove.click();
  await expect(page.getByText('Removed your file receipt',{exact:false})).toBeVisible();
  expect(removes).toBe(2);
});

test('pool pressure remains visible when activity fails and maintenance requires confirmation', async ({page}) => {
  await stubApi(page);
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,user:{id:'owner',tenantId:'shared'},providers:[]}}));
  await page.route('**/v1/access',r=>r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'owner'},platform:{permissions:['platform.maintain','platform.read']},roles:[]}}));
  let samples = 0;
  await page.route('**/v1/admin/pools',r=>r.fulfill({json:{sampledAt:new Date().toISOString(),
    pools:[{used:++samples === 1 ? 8 : 3,maximum:8}]}}));
  const calls: string[] = [];
  await page.route('**/v1/op',r=>{
    const {name} = r.request().postDataJSON();
    calls.push(name);
    return name === 'ops.index_health' ? r.fulfill({json:{name,rows:[]}}) :
      r.fulfill({status:503,json:{error:{message:'Database busy'}}});
  });
  await page.goto('/operator?section=activity');
  await expect(page.getByText('At capacity',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Refresh pools'}).click();
  await expect(page.getByText('Below capacity')).toBeVisible();
  await page.goto('/operator?section=repair');
  await page.getByRole('button',{name:'Refresh statistics (ANALYZE)'}).click();
  await page.getByRole('dialog').getByRole('button',{name:'Cancel'}).click();
  expect(calls).not.toContain('ops.analyze_substrate');
});

test('expired browser session clears private context without replaying the rejected action', async ({page}) => {
  await stubApi(page);
  let checks = 0, writes = 0;
  await page.route('**/v1/auth/me',r=>r.fulfill({json:++checks===1
    ? {authenticated:true,user:{id:'old',tenantId:'tenant',email:'private@example.test'},providers:[]}
    : {authenticated:false,user:null,providers:[]}}));
  await page.route('**/v1/feedback',r=>{ writes++; return r.fulfill({status:401,json:{}}); });
  await page.goto('/explore');
  await expect.poll(async ()=>page.evaluate(async ()=>{
    const module = '/src/store.ts';
    const {useAppStore} = await import(module);
    return useAppStore.getState().authUser?.id;
  })).toBe('old');
  expect(checks).toBe(1);
  await page.evaluate(async () => {
    const module = '/src/store.ts', transport = '/src/api/client.ts';
    const {useAppStore} = await import(module);
    const {apiPost} = await import(transport);
    useAppStore.getState().setSession('private');
    useAppStore.getState().setQuoteId('previous');
    await apiPost('/v1/feedback',{}).catch(()=>{});
  });
  await expect.poll(async ()=>page.evaluate(async ()=>{
    const module = '/src/store.ts';
    const {useAppStore} = await import(module);
    const {authUser,session,quoteId,authReady} = useAppStore.getState();
    return {authUser,session,quoteId,authReady};
  })).toEqual({authUser:null,session:null,quoteId:'',authReady:true});
  expect(checks).toBe(2);
  expect(writes).toBe(1);
});

test('an interrupted event checkout resumes its own unconsumed quote without another preflight', async ({page}) => {
  await stubApi(page,{signedIn:true});
  const id='9a496dc2-e711-4c70-90c8-7798a27b62f2';
  const quote = {quote_id:'q_host', tenant:'test', service_id:'competition.host', units:1,
    consumed:false, status:'pending_payment', expires_at:'2099-01-01T00:00:00Z',stripe_checkout_url:'/checkout-fixture'};
  let starts = 0, preflights = 0, reads = 0;
  await page.route('**/v1/competitions/formats',r=>r.fulfill({json:{formats:[],pairings:[],free_entrants:1,host_service:quote.service_id}}));
  await page.route('**/v1/competitions/'+id,r=>r.fulfill({json:{id,title:'Cup',session:null,format:'round-robin',pairing:'random',status:'registration',
    entrants:['A','B'].map((name,i)=>({id:String(i),name,seed:i+1})),matches:[],host:true,retention:{frozen:false,delete_on:null}}}));
  await page.route('**/v1/competitions/'+id+'/start',r=>{
    starts++;
    if(starts>1) expect(r.request().headers()['x-laplace-quote-id']).toBe(quote.quote_id);
    return r.fulfill({status:402,json:{error:{message:'Payment required'}}});
  });
  await page.route('**/v1/billing/preflight',r=>{preflights++;return r.fulfill({json:quote});});
  await page.route('**/v1/billing/quotes/q_host',r=>{reads++;return r.fulfill({json:quote});});
  await page.route('**/checkout-fixture',r=>r.fulfill({contentType:'text/html',body:'checkout'}));
  for (let attempt=0;attempt<2;attempt++) {
    await page.goto('/events/'+id);
    const start = page.getByRole('button',{name:'Start event'});
    await expect(start).toBeEnabled();
    expect(starts).toBe(attempt);
    await start.click();
    await expect(page).toHaveURL('/checkout-fixture');
  }
  expect({starts,preflights,reads}).toEqual({starts:2,preflights:1,reads:1});
  quote.tenant='other';
  await page.goto('/events/'+id);
  await page.getByRole('button',{name:'Start event'}).click();
  await expect(page.getByText(/Check the existing hosting charge/)).toBeVisible();
  expect(preflights).toBe(1);
});
