import { test, expect, type Page } from '@playwright/test';
import { stubApi } from './fixtures/api';

const config = {site:'lichess', user:'SiteName', fideId:'123456', linkedOnly:'true', ingest:'true', all:'true'};
const playerJob = {id:'import-1', kind:'PlayerGamesFetch', config, summary:{done:0,total:0}, artifacts:{}};
const roster = {id:'list-1', kind:'FideRoster', state:'Completed', summary:{done:0,total:0}, artifacts:{}};
const catalog = {engines:{}, jobs:[
  {kind:'player-profile', default:{ingest:'true', site:'chesscom'}},
  {kind:'player-games-fetch', default:{ingest:'true', site:'chesscom', all:'true', max:'1000'}},
  {kind:'fide-search', default:{limit:'25'}},
  {kind:'fide-roster', default:{ingest:'false', limit:'25', maxPerPlayer:'200', site:'lichess', cohort:'open', population:'ranked', everyAccount:'false'}},
]};
const row = {title:'Roster results', columns:['Rank','ID','Player'], rows:[['1','123456','Player One']],
  action:{label:'Import',kind:'fide-profile',configKey:'fideId',valueColumn:1,preferredSite:'lichess',gamesPerPlayer:10001,
    accounts:{'123456':[ {site:'lichess',user:'SiteName'}, {site:'lichess',user:'Another'},
      {site:'lichess',user:'Disputed',conflict:true}, {site:'chesscom',user:'OtherSite'} ]}}};

async function chess(page: Page, options: {manage?:boolean; running?:boolean; extraRows?:number} = {}) {
  await stubApi(page, {signedIn:true});
  await page.route('**/v1/auth/me', r=>r.fulfill({json:{authenticated:true,user:{id:'reader',tenantId:'shared'},providers:[]}}));
  await page.route('**/v1/access', r=>r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'member'},
    platform:{permissions:options.manage === false ? [] : ['ingestion.manage']},roles:[]}}));
  const calls = {posts:[] as {kind:string;config:Record<string,string>}[], playerOffsets:[] as string[]};
  await page.route(url=>url.pathname.startsWith('/chess/db/'), r=>{
    const url = new URL(r.request().url());
    if (url.pathname !== '/chess/db/player') return r.fulfill({json:[]});
    const offset = url.searchParams.get('offset') || '0';
    calls.playerOffsets.push(offset);
    return r.fulfill({json:{name:'PlayerOne', overall:{games:0}, offset:Number(offset), games:[],
      aliases:[{kind:'chesscom',name:'OtherSite',games:0},{kind:'lichess',name:'SiteName',games:0}],
      fide:{id:'123456',name:'Player One'}}});
  });
  await page.route(url=>url.pathname.startsWith('/chess/lab/'), r=>{
    const path = new URL(r.request().url()).pathname;
    if (path.endsWith('/catalog')) return r.fulfill({json:catalog});
    if (path.endsWith('/jobs')) return r.fulfill({json:options.running ? [{...playerJob,state:'Running'}]
      : calls.posts.some(p=>p.kind==='fide-roster') ? [roster] : []});
    if (path.endsWith('/start')) {
      const post = r.request().postDataJSON();
      calls.posts.push(post);
      return r.fulfill({json:{jobId:post.kind === 'fide-roster' ? roster.id : playerJob.id}});
    }
    if (path.endsWith('/list-1/events')) return r.fulfill({contentType:'text/event-stream',body:'data: '+JSON.stringify({...row,rows:[...row.rows,
      ...Array.from({length:options.extraRows??0},(_,i)=>[String(i+2),String(700000+i),'Other '+i])]})+'\n\n'});
    if (path.endsWith('/import-1')) return r.fulfill({json:{...playerJob,state:options.running ? 'Running' : 'Completed'}});
    return r.fulfill({status:404,json:{error:'Unknown job'}});
  });
  return calls;
}

test('a known player with no local games can be imported in place without typing an ID',async ({page})=>{
  const calls = await chess(page);
  await page.goto('/chess/players/PlayerOne?offset=25');
  const button = page.getByRole('button',{name:/Import games · Lichess · SiteName · full archive/});
  await expect(button).toBeEnabled();
  const before = calls.playerOffsets.length;
  expect(calls.posts).toHaveLength(0);
  await button.click();
  await expect(page.getByText('SiteName · Completed')).toBeVisible();
  await expect.poll(()=>calls.playerOffsets.length).toBeGreaterThan(before);
  expect(calls.posts).toEqual([{kind:'player-games-fetch',config}]);
  expect(calls.playerOffsets.every(o=>o==='25')).toBeTruthy();
  await expect(page).toHaveURL(/\/chess\/players\/PlayerOne\?offset=25$/);
});

test('returning to a running import prevents another submission',async ({page})=>{
  const calls = await chess(page,{running:true});
  await page.goto('/chess/players/PlayerOne');
  await expect(page.getByText('SiteName · Running')).toBeVisible();
  await expect(page.getByRole('button',{name:/Import games · Lichess/})).toBeDisabled();
  expect(calls.posts).toHaveLength(0);
});

test('a reader keeps the FIDE profile with no import controls',async ({page})=>{
  const calls = await chess(page,{manage:false});
  await page.goto('/chess/players/PlayerOne');
  await expect(page.getByText('ID 123456',{exact:true})).toBeVisible();
  await expect(page.getByRole('button',{name:/Import games ·/})).toHaveCount(0);
  expect(calls.posts).toHaveLength(0);
});

test('roster accepts larger scopes, rejects blanks and preserves provider and limit on a row action',async ({page})=>{
  const calls = await chess(page);
  await page.goto('/lab/import');
  await page.getByRole('option',{name:/Browse & seed FIDE/}).click();
  const games = page.getByRole('spinbutton',{name:'Games per player'});
  const browse = page.getByRole('button',{name:'Browse roster'});
  await expect(games).toHaveValue('200');
  await games.fill('');
  await expect(browse).toBeDisabled();
  await games.fill('10001');
  await page.getByRole('spinbutton',{name:'Top players'}).fill('105');
  await browse.click();
  await expect(page.getByText(/Disputed has competing/)).toBeVisible();
  await expect(page.getByRole('button',{name:/Import games · Chess.com/})).toHaveCount(0);
  await expect(page.getByRole('button',{name:/Lichess · Another/})).toBeEnabled();
  await page.getByRole('button',{name:/Lichess · SiteName · up to 10001/}).click();
  await expect(page.getByText('SiteName · Completed')).toBeVisible();
  await expect(page.getByText('Roster results')).toBeVisible();
  expect(calls.posts[0]).toMatchObject({kind:'fide-roster',config:{limit:'105',site:'lichess',maxPerPlayer:'10001',ingest:'false'}});
  expect(calls.posts[1]).toEqual({kind:'player-games-fetch',config:{...config,all:'false',max:'10001'}});
});

test('lookups preserve drafts and each provider has its own account',async ({page})=>{
  const calls = await chess(page);
  await page.goto('/lab/import');
  const games = page.getByRole('option',{name:/Ingest player games/});
  await games.click();
  const name = page.getByRole('textbox',{name:'Username'});
  await name.fill('FirstHandle');
  await page.getByRole('option',{name:/Find FIDE identity/}).click();
  await page.getByRole('textbox',{name:'Player name'}).fill('Someone');
  await games.click();
  await expect(name).toHaveValue('FirstHandle');
  const source = page.getByRole('radiogroup',{name:'Profile source'});
  await source.getByText('LICHESS').click();
  await expect(name).toHaveValue('');
  await name.fill('SecondHandle');
  await source.getByText('CHESS.COM').click();
  await expect(name).toHaveValue('FirstHandle');
  expect(calls.posts).toHaveLength(0);
});

test('all linked previews omit disabled caps and table paging does not change the selection',async ({page})=>{
  const calls = await chess(page,{extraRows:101});
  await page.goto('/lab/import');
  await page.getByRole('option',{name:/Browse & seed FIDE/}).click();
  await page.getByText('All with eligible accounts',{exact:true}).click();
  await page.getByLabel('Every eligible account',{exact:true}).click();
  await page.getByLabel('Full archive per account',{exact:true}).click();
  await expect(page.getByRole('spinbutton',{name:'Top players'})).toHaveCount(0);
  await expect(page.getByRole('spinbutton',{name:'Games per player'})).toHaveCount(0);
  await page.getByRole('button',{name:'Browse roster'}).click();
  await expect(page.getByText(/Rows 1–25 of 102 matching/)).toBeVisible();
  for (let i=0;i<4;i++) await page.getByRole('button',{name:'Next rows'}).click();
  await expect(page.getByText('Other 100',{exact:true})).toBeVisible();
  await page.getByLabel('Filter returned rows').fill('Another');
  await expect(page.getByText('Player One',{exact:true})).toBeVisible();
  expect(calls.posts).toEqual([{kind:'fide-roster',config:{cohort:'open',site:'lichess',
    population:'all-linked',everyAccount:'true',all:'true',ingest:'false'}}]);
});
