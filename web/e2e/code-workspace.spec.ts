import { test, expect } from '@playwright/test';
import { stubApi } from './fixtures/api';

for (const status of [200, 422]) test('Code keeps a pending pass, selected unit and HTTP '+status+' receipt on Back', async ({page}) => {
  await stubApi(page,{signedIn:true});
  const file='1'.repeat(32),unit='2'.repeat(32);
  const snippet='int answer(void);';
  let searches=0, completions=0;
  let finish!: () => void;
  const pending = new Promise<void>(resolve => { finish = resolve; });
  await page.route('**/v1/code/search', r => {
    searches++;
    return r.fulfill({json:{query_entity_id:'a'.repeat(32),indexed_files:1,indexed_chunks:1,rows:[
      {file_id:file,unit_id:unit,path:'repo/unit.h',kind:'declaration',language:'c',matched_key_count:2,snippet}
    ]}});
  });
  await page.route('**/v1/code/completions',async r=>{
    completions++;
    await pending;
    return r.fulfill({status,json:{id:'recorded-run',verified:status===200,candidate_id:unit,
      failure_kind:status===422?'code_forward_unresolved':null,
      attempts:status===200?[{attempt:1,verified:true,tool_available:true,exit_code:0,candidate_id:unit}]:[]}});
  });
  await page.goto('/code');
  const prompt=page.getByLabel('Code prompt / specification');
  const run=page.getByRole('button',{name:'Run Code OODA pass'});
  const attempts=page.getByLabel(/Max OODA attempts/);
  const query=page.getByLabel('Query',{exact:true});
  const hit=page.getByRole('link',{name:'repo/unit.h',exact:true});
  await query.fill('answer');
  await page.getByLabel('Path filter (optional)').fill('repo/');
  await page.getByRole('button',{name:'Search code',exact:true}).click();
  await prompt.fill('private draft');
  await attempts.fill('');
  await expect(run).toBeDisabled();
  await attempts.fill('2');
  await run.click();
  await expect.poll(()=>completions).toBe(1);
  await hit.click();
  await expect(page).toHaveURL(new RegExp('/explore/entity/'+file));
  expect(page.url()).not.toContain('private');
  finish();
  await page.goBack();
  await expect(page.getByText('recorded-run',{exact:true})).toBeVisible();
  await expect(page.getByText('HTTP '+status,{exact:false})).toBeVisible();
  await expect(prompt).toHaveValue('private draft');
  await expect(attempts).toHaveValue('2');
  await expect(query).toHaveValue('answer');
  await expect(page.getByLabel('Path filter (optional)')).toHaveValue('repo/');
  await page.getByRole('button',{name:unit,exact:true}).click();
  await expect(page).toHaveURL(new RegExp('peek='+unit));
  await page.keyboard.press('Escape');
  await page.getByRole('button',{name:'Insert snippet and source IDs into prompt'}).click();
  await expect(prompt).toHaveValue('private draft\n\nrepo/unit.h\nFile '+file+'\nUnit '+unit+'\n'+snippet);
  await expect(page.getByText(/Last receipt is for an earlier draft/)).toBeVisible();
  await hit.click();
  await page.goBack();
  await expect(page.getByText('recorded-run',{exact:true})).toBeVisible();
  await expect(prompt).toHaveValue(/int answer/);
  expect(searches).toBe(1);
  expect(completions).toBe(1);
  expect(page.url()).not.toContain('repo');
});
