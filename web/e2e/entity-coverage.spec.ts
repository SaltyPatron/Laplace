import { test, expect, type Page } from '@playwright/test';
import { stubApi } from './fixtures/api';

const hex = (n: number) => n.toString(16).padStart(32, '0');
const id = hex(42);
const path = '/v1/explore/entities/' + id;
const sources = '/explore/sources?entity=' + id;
const scan = {
  full: false, consensus_out_truncated: false, consensus_in_truncated: false,
  evidence_truncated: false, consensus_limit: 80, evidence_limit: 40,
};
const entity = {
  id_hex: id, label: 'Sample', exists: true, physicalities: [], constituents: [],
  consensus_in: [], consensus_out: [], evidence: [], evidence_count: 0, senses: [], salient_facts: [], scan,
};

test.beforeEach(async ({page}) => {
  await stubApi(page, { signedIn: true });
  await page.route('**/v1/billing/plans', r => r.fulfill({ json: { billing_enforced: false, data: [] } }));
  await page.route('**/v1/capabilities', r => r.fulfill({ json: { endpoints: { entity_facets: { status: 'absent' } } } }));
  await page.route('**/v1/explore/catalog?**', r => r.fulfill({ json: { sources: [] } }));
  await page.route(url => url.pathname === path, r => r.fulfill({ json: { entity } }));
});

test('Next to counts each side separately, exposes occurrences and retries the same page', async ({page}) => {
  let fail = true;
  await page.route(url => url.pathname === path + '/next-to', r => {
    const q = new URL(r.request().url()).searchParams;
    const offset = Number(q.get('offset'));
    if (offset && fail) {
      fail = false;
      return r.fulfill({ status: 504, json: { error: { message: 'Adjacency timed out' } } });
    }
    const rows = (direction: string, count: number) => Array.from({length: count}, (_, i) => ({
      direction, peer_id_hex: hex(1000 + i + offset), peer_label: direction + (offset + i + 1), occurrences: 12, paths: 7,
    }));
    return r.fulfill({ json: { id_hex: id, offset, precedes_more: false, follows_more: !offset,
      items: [...rows('precedes', offset ? 0 : 100), ...rows('follows', offset ? 1 : 100)] } });
  });
  await page.goto('/explore/entity/' + id + '?lens=next-to');
  await expect(page.getByText(/Before · 1–100 of 100 peers.*After · 1–100 of unknown total/)).toBeVisible();
  await expect(page.getByText('12 occurrences · 7 paths').first()).toBeVisible();
  await page.getByRole('button', { name: 'Next', exact: true }).click();
  await expect(page.getByText('Previous page', {exact: true})).toBeVisible();
  await page.getByText('Try again', {exact: true}).click();
  await expect(page.getByText(/After · 101–101 of 101 peers/)).toBeVisible();
  await expect(page.getByText('follows101', {exact: true})).toBeVisible();
  await expect(page.getByRole('button', {name: 'Next', exact: true})).toBeDisabled();
  await page.goBack();
  await expect(page.getByText(/Before · 1–100 of 100 peers/)).toBeVisible();
});

test('Occurs with distinguishes shared paths from peers and keeps the last page reachable', async ({page}) => {
  await page.route(url => url.pathname === path + '/occurs-with', r => {
    const offset = Number(new URL(r.request().url()).searchParams.get('offset'));
    return r.fulfill({json: { id_hex: id, offset, has_more: !offset, items: Array.from({length: 100}, (_, i) => ({
      peer_id_hex: hex(i+offset+1000), peer_label: 'Peer ' + (i+offset+1), co_paths: 7, salience: 1,
    })) }});
  });
  await page.goto('/explore/entity/' + id + '?lens=occurs-with');
  await expect(page.getByText(/Peers · 1–100 of unknown total/)).toBeVisible();
  await expect(page.getByText('7 paths').first()).toBeVisible();
  await page.getByRole('button', {name:'Next',exact:true}).click();
  await expect(page.getByText(/Peers · 101–200 of 200 peers/)).toBeVisible();
  await expect(page.getByText('Peer 200', {exact:true})).toBeVisible();
});

test('member pages and unscored peer containers load, fail and retry independently', async ({page}) => {
  const memberReads: number[] = [];
  let peerReads = 0;
  await page.route(url => url.pathname === path + '/members', r => {
    const limit = Number(new URL(r.request().url()).searchParams.get('limit'));
    memberReads.push(limit);
    return r.fulfill({json: {members: {id_hex:id,limit,truncated:limit === 100,
      members: Array.from({length:limit === 100 ? 100 : 101}, (_, i) => ({
        member_id_hex:hex(i+100),member_label:'Member '+(i+1),kind:'binding',eff_mu:0.5,witnesses:2,
      }))}}});
  });
  await page.route(url => url.pathname === path + '/peers', r => {
    const limit = Number(new URL(r.request().url()).searchParams.get('limit'));
    if (++peerReads === 1) return r.fulfill({status:503,json:{error:{message:'Peers unavailable'}}});
    return r.fulfill({json: {peers: {id_hex:id,limit,truncated:false,peer_scope:'Claims and containers',
      peers:[{peer_id_hex:hex(55),peer:'Unscored path',route:1,strength:null,kind:'peer'}]}}});
  });
  await page.goto(sources+'&detail=links');
  await expect(page.getByText(/Members 1–100 · 100 links loaded · more available/)).toBeVisible();
  await page.getByRole('button',{name:'Retry peers'}).click();
  await expect(page.getByText('Unscored path',{exact:true})).toBeVisible();
  const nav = page.getByRole('navigation',{name:'Members pages'});
  await nav.getByRole('button',{name:'Next'}).click();
  await expect(page.getByText('Member 101',{exact:true})).toBeVisible();
  await page.goBack();
  await expect(page.getByText('Member 1',{exact:true})).toBeVisible();
  expect(memberReads).toEqual([100,200]);
  expect(peerReads).toBe(2);
});

test('all claims and testimony preserves a filter across failure, retry and reset', async ({page}) => {
  let fullReads = 0;
  await page.route(url => url.pathname === path, r => {
    const q = new URL(r.request().url()).searchParams;
    const full = q.get('consensus_limit') === '-1' && q.get('evidence_limit') === '-1';
    if (full && ++fullReads === 1) return r.fulfill({status:504,json:{error:{message:'Expansion timed out'}}});
    const claims = Array.from({length:full?81:80}, (_,i)=>({
      type:'related',entity_id_hex:hex(i+400),entity_label:i===80?'Later result':'Entry '+i,
      claim_id_hex:hex(i+800),eff_mu:0.7,witnesses:1,
    }));
    const evidence = Array.from({length:full?41:40}, (_,i)=>({
      type_label:'binding',object_id:hex(400+i),object_label:'Entry '+i,claim_id:hex(800+i),source_label:'Source',
    }));
    return r.fulfill({json:{entity:{...entity,consensus_out:claims,evidence,evidence_count:41,
      scan:{...scan,consensus_out_truncated:!full,evidence_truncated:!full,evidence_limit:full?null:40}}}});
  });
  await page.goto(sources+'&inspect=1');
  await expect(page.getByText(/Outgoing · 80 loaded · more available/)).toBeVisible();
  const filter = page.getByLabel('Filter recorded relations');
  await filter.fill('Later result');
  const more = page.getByRole('button',{name:'Load all claims and testimony'});
  await more.click();
  await expect(page.getByText(/Expansion timed out/)).toBeVisible();
  await expect(filter).toHaveValue('Later result');
  await more.click();
  await expect(page.getByText('Later result',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:/Reset \(1\/81 loaded/}).click();
  await expect(filter).toHaveValue('');
  await page.getByText('Provenance',{exact:true}).first().click();
  await expect(page.getByText(/Testimony · 41 of 41 rows loaded · complete/)).toBeVisible();
  expect(fullReads).toBe(2);
});

test('full export refuses missing coverage and bounded downloads keep the exact link scope', async ({page}) => {
  const requests: { full: boolean; members_limit: number; peers_limit: number }[] = [];
  await page.route(url => url.pathname === path + '/export', r => {
    const body = r.request().postDataJSON();
    requests.push(body);
    return r.fulfill({json:{ export:{id_hex:id,entity,members:[],peers:[],scan:body.full ? scan : {
      ...scan, members_loaded:0,peers_loaded:0,members_truncated:false,peers_truncated:true,
      peers_limit:body.peers_limit,members_limit:body.members_limit,peer_scope:'Claims and containers',
    }}}});
  });
  const downloaded: string[] = [];
  page.on('download', d => downloaded.push(d.suggestedFilename()));
  await page.goto(sources+'&detail=export');
  await page.getByRole('button',{name:'Review export scope'}).click();
  const confirm = page.getByRole('button',{name:/Confirm download/});
  await confirm.click();
  await expect(page.getByText(/did not confirm member and peer coverage/)).toBeVisible();
  expect(downloaded).toHaveLength(0);
  await page.getByRole('checkbox',{name:/Full scan/}).uncheck();
  await page.getByLabel('Member links (-1 = all)').fill('101');
  await page.getByLabel('Peer links (-1 = all)').fill('0');
  const download = page.waitForEvent('download');
  await confirm.click();
  expect((await download).suggestedFilename()).toMatch(/laplace-export/);
  await expect(page.getByText(/0 member links \(complete\).*0 peer links \(partial\)/)).toBeVisible();
  expect(requests).toMatchObject([{full:true,members_limit:-1,peers_limit:-1},{full:false,members_limit:101,peers_limit:0}]);
});
