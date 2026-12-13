import {test,expect} from '@playwright/test';
import {stubApi} from './fixtures/api';

for (const ingest of [true,false]) test('corpus preview with ingestion permission '+ingest,async ({page})=>{
  await stubApi(page,{signedIn:true});
  await page.route('**/v1/auth/me',r=>r.fulfill({json:{authenticated:true,providers:[],user:{id:'member',tenantId:'shared',email:'member@example.test'}}}));
  await page.route('**/v1/access',r=>r.fulfill({json:{authenticated:true,workspace:{tenantId:'shared',role:'member'},platform:{permissions:['platform.read',...(ingest?['ingestion.manage']:[])]},roles:[]}}));
  const calls:string[]=[];
  await page.route('**/v1/recipe-studio/*',r=>{
    calls.push(r.request().url().split('/').pop()!);
    return r.fulfill({json:{recipe_dsl:'name demo',lint:{valid:true,warnings:[],errors:[],summary:{}},executed:true,ok:true,
      records_count:1,claims_count:1,source:'demo',witness:'Test',trust_class:'UserCuratedResource'}});
  });
  await page.goto('/foundry');
  await page.getByLabel('Sample filename').fill('one.txt');
  await page.getByLabel('Sample text').fill('cloud');
  await page.getByText('Draft recipe',{exact:true}).click();
  await page.getByText('Inspect sample',{exact:true}).click();
  await expect(page.getByText(/1 records/)).toBeVisible();
  expect(calls).toEqual(['draft','inspect']);
  if(!ingest){
    await expect(page.getByText('Review admission')).toHaveCount(0);
    return;
  }
  await page.getByLabel('Source name').fill('demo');
  await page.getByLabel('Witness name').fill('Test');
  await page.getByText('Review admission').click();
  await page.getByLabel('Sample text').fill('edited');
  await expect(page.getByText('Admit sample')).toHaveCount(0);
  await page.getByText('Inspect sample',{exact:true}).click();
  await page.getByText('Review admission').click();
  await page.getByText('Admit sample').click();
  await expect(page.getByText(/Admission command completed/)).toBeVisible();
  expect(calls).toEqual(['draft','inspect','inspect','admit']);
});

test('checkpoint download retry does not repeat the export or use the compile quote',async ({page})=>{
  await stubApi(page,{signedIn:true});
  for(const name of ['recipe','synthesis']) await page.route('**/v1/billing/'+name+'/quote',r=>r.fulfill({json:{quote_id:name,estimated_parameters:42}}));
  let exports=0,downloads=0;
  await page.route('**/v1/synthesis/export',r=>{
    exports++;
    expect(r.request().headers()['x-laplace-quote-id']).toBe('synthesis');
    expect(r.request().postDataJSON()).toMatchObject({num_heads:4,hidden_dim:256,max_vocab:32000});
    return r.fulfill({json:{id:'demo',bytes:3,format:'gguf',download_ticket:'private-ticket',sha256:'f'.repeat(64)}});
  });
  await page.route('**/v1/synthesis/download',r=>++downloads===1?r.fulfill({status:503}):r.fulfill({body:'abc',contentType:'application/octet-stream'}));
  await page.goto('/foundry');
  await page.getByText('Preflight synthesis quote').click();
  await page.getByText('Preflight recipe quote').click();
  await page.getByText('Export Mold-a-Model checkpoint').click();
  await page.getByText('Download checkpoint').click();
  await expect(page.getByText(/Download failed/)).toBeVisible();
  const download=page.waitForEvent('download');
  await page.getByText('Download checkpoint').click();
  expect((await download).suggestedFilename()).toMatch(/gguf$/);
  expect(exports).toBe(1);
  await expect(page.locator('body')).not.toContainText('private-ticket');
});
