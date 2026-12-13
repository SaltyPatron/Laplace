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
  await page.route('**/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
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
  await page.route('**/v1/explore/entities/'+id,route => route.fulfill({json:{entity:{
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
