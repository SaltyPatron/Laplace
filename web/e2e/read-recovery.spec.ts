import { expect, test } from '@playwright/test';
import { stubApi } from './fixtures/api';

test('measure source visits and retire interrupted reads during simulated ingestion', async ({page}, info) => {
  await stubApi(page);
  let count = 0;
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  const timings: Record<string, number>[] = [];
  await page.route('**/v1/explore/catalog*', async route => {
    const turn = ++count;
    if (turn === 5) expect(new URL(route.request().url()).searchParams.get('fresh')).toBe('true');
    if (turn === 3) await held;
    const source = { key: 'Registration ' + turn, stage:'language', layer:'lexical', role:'lexicon',
      id_hex: String(turn).repeat(32), evidence:turn, content:0 };
    await route.fulfill({json:{sources:[source],stages:[],counts:[],featured_refs:[],top_relations:[],consensus:{consensusRows:0}}});
  });
  for (const turn of [1,2,3,4]) {
    const start = performance.now();
    const before = count;
    if (turn === 1) await page.goto('/explore/sources');
    else if (turn === 4) await page.getByRole('navigation',{name:'Primary navigation'}).getByRole('link',{name:'Sources',exact:true}).click();
    else await page.reload();
    if (turn === 3) {
      await expect.poll(()=>count).toBe(3);
      await page.getByRole('navigation',{name:'Primary navigation'}).getByRole('link',{name:'Highway',exact:true}).click();
      await expect(page).toHaveURL(/explore\/highway/);
      release();
    } else {
      await expect(page.getByText('Registration '+turn,{exact:true}).first()).toBeVisible();
    }
    timings.push({turn, catalogRequests: count-before, elapsedMs: Math.round(performance.now()-start)});
    expect(count).toBe(turn);
  }
  await expect(page.getByText('Registration 3',{exact:true})).toHaveCount(0);
  await page.getByRole('button',{name:'Reload catalogue',exact:true}).click();
  await expect(page.getByText('Registration 5',{exact:true}).first()).toBeVisible();
  expect(count).toBe(5);
  await info.attach('source-read-fixtures.json',{body:JSON.stringify(timings),contentType:'application/json'});
});
