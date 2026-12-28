import { test, expect } from '@playwright/test';
import { stubApi } from './fixtures/api';

const hex = (n: number) => n.toString(16).padStart(32, '0');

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
