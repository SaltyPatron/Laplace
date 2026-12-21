import { test, expect } from '@playwright/test';
import field from './fixtures/native-response-field-sample.json' with { type: 'json' };
import lexicon from './fixtures/native-lexicon-readings-sample.json' with { type: 'json' };

// Selected rows from the real Native read on staging, 2026-10-31. The fixture
// includes an incoming UCD definition, Native containment, geometry and enough
// distinct claims to exercise paging without counting paths as meanings.
test('comparison leads with meanings and witnessed relationships, with inspection collapsed', async ({ page }) => {
  const side = (label: string, id: string) => ({
    id, label, record: { confirmed: 0, contested: 0, refuted: 0, thin: 1 }, top_facts: [],
  });
  await page.route('**/v1/auth/me', (route) => route.fulfill({ json: { authenticated: false, user: null, providers: [], devPrincipal: 'test' } }));
  await page.route('**/v1/explore/matchup?*', (route) => route.fulfill({ json: {
    x: side('love', '1f6b396352c04d342e21754b7bebc75e'),
    y: side('hate', 'bb706b06e393963d1f85db760ba5040d'), tape: [],
  } }));
  await page.route('**/v1/explore/matchup/verdict?*', (route) => route.fulfill({ json: {
    plane: 'direct witnessed claims', verdict: 'No direct witnessed claim connects these entities.',
  } }));
  await page.route('**/v1/explore/response-field?*', (route) => route.fulfill({ json: { ...field, ...lexicon } }));
  await page.route('**/v1/explore/lexicon?*', (route) => route.fulfill({ json: { ...field, ...lexicon, object: 'lexicon' } }));
  const inspectionRequests: string[] = [];
  page.on('request', (request) => { if (request.url().includes('/v1/explore/response-field?')) inspectionRequests.push(request.url()); });
  await page.goto('/explore/matchup/love/hate');
  await expect(page.getByRole('heading', { name: 'Meanings and usage', exact: true })).toHaveCount(2);
  await expect(page.getByText(lexicon.readings[0].text, { exact: true })).toBeVisible();
  await expect(page.getByText(lexicon.readings[1].text, { exact: true })).toBeVisible();
  await expect(page.getByText('is antonym of', { exact: true })).toBeVisible();
  await expect(page.getByText('No direct witnessed claim connects these entities.', { exact: true })).not.toBeVisible();
  await expect(page.getByRole('heading', { name: 'Response field', exact: true })).not.toBeVisible();
  const extended = page.getByText('Explore relationships up to two links per subject', { exact: true });
  await expect(extended).toHaveCount(1);
  const twoLinks = page.waitForRequest(request => {
    const url = new URL(request.url());
    return url.pathname === '/v1/explore/lexicon' && url.searchParams.get('rounds') === '2';
  });
  await extended.click();
  await twoLinks;
  await expect(page.getByRole('heading', { name: 'Meanings and usage', exact: true })).toHaveCount(4);
  await expect(page.getByText('Reading extended relationships…')).toHaveCount(0);
  await extended.click();
  expect(inspectionRequests).toHaveLength(0);
  await page.locator('summary').filter({ hasText: 'Inspect supporting records' }).click();
  await expect(page.getByRole('heading', { name: 'Response field', exact: true })).toBeVisible();
  await expect(page.getByText('No recorded definitions were found for this entity.')).toHaveCount(0);
  await expect(page.getByText('Page 1 of 2', { exact: true })).toBeVisible();
  const incoming = field.rows.find((row) => row.outbound === false)!;
  const row = page.locator('li').filter({ has: page.getByRole('link', { name: incoming.label, exact: true }) }).first();
  await expect(row).toContainText('←');
  await row.locator('summary').click();
  await expect(row.getByRole('link', { name: 'Recorded claim' })).toHaveAttribute('href', `/explore/entity/${incoming.claim_id}`);
  await expect(row).toContainText('volatility');
  await page.getByRole('button', { name: 'Next', exact: true }).click();
  await expect(page.getByText('Page 2 of 2', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Containment (2)', exact: true }).click();
  await expect(page.getByText('is contained in').first()).toBeVisible();
  await page.getByRole('button', { name: 'Shape (2)', exact: true }).click();
  await expect(page.getByText(/Fréchet/).first()).toBeVisible();
});

test('embedded entity comparison swaps route subject cleanly and falls back to attested facts', async ({ page }) => {
  const bananaId = '2a2d99807023164b7dd2681b8f323270';
  const appleId = 'fb4a699eb6f2f0321b07939be4ad1e10';
  const entities: Record<string, { id: string; label: string; facts: { type: string; fact: string; eff_mu: number; witnesses: number }[] }> = {
    [bananaId]: { id: bananaId, label: 'banana', facts: [{ type: 'member', fact: 'NOUN', eff_mu: 0.14, witnesses: 2 }] },
    [appleId]: { id: appleId, label: 'apple', facts: [{ type: 'member', fact: 'noun.food', eff_mu: 0.13, witnesses: 2 }] },
  };
  await page.route('**/v1/auth/me', (route) => route.fulfill({ json: { authenticated: false, user: null, providers: [], devPrincipal: 'test' } }));
  await page.route('**/v1/entities/*', (route) => {
    const id = route.request().url().includes(appleId) ? appleId : bananaId;
    const item = entities[id];
    return route.fulfill({ json: { ref: { id: item.id, label: item.label, tier: 1, kind: null }, exists: true, size: 1, physicalities: [], constituents: [] } });
  });
  await page.route('**/v1/explore/entities/*', (route) => {
    const id = route.request().url().includes(appleId) ? appleId : bananaId;
    const item = entities[id];
    return route.fulfill({ json: { id_hex: item.id, label: item.label, exists: true, tier: 1, type: null, physicalities: [], constituents: [] } });
  });
  await page.route('**/v1/explore/matchup?*', (route) => {
    const url = new URL(route.request().url());
    const xKey = url.searchParams.get('x') === appleId || url.searchParams.get('x') === 'apple' ? appleId : bananaId;
    const yKey = url.searchParams.get('y') === bananaId || url.searchParams.get('y') === 'banana' ? bananaId : appleId;
    const xItem = entities[xKey];
    const yItem = entities[yKey];
    return route.fulfill({ json: {
      x: { id: xItem.id, label: xItem.label, record: { confirmed: 4, contested: 0, refuted: 0, thin: 0 }, top_facts: xItem.facts },
      y: { id: yItem.id, label: yItem.label, record: { confirmed: 5, contested: 0, refuted: 0, thin: 0 }, top_facts: yItem.facts },
      tape: [{ holder: 'both', type: 'member', fact: 'NOUN', eff_mu: 0.14 }],
    } });
  });
  await page.route('**/v1/explore/lexicon?*', (route) => {
    const url = new URL(route.request().url());
    const xIsApple = url.searchParams.get('x') === appleId;
    return route.fulfill({ json: {
      object: 'lexicon', rounds: 2, fanout: 0, nearest: 0, rows: [],
      readings: xIsApple
        ? [{ side: 1, text: 'fruit with red or yellow or green skin', relation: 'definition', via: 'i77708', claim_ids: ['a1', 'a2'], witnesses: 2, standing: 1177 }]
        : [{ side: 1, text: 'elongated crescent-shaped yellow fruit', relation: 'definition', via: 'i77804', claim_ids: ['b1', 'b2'], witnesses: 2, standing: 1177 }],
      connections: [{
        relation: 'hypernym', claim_id: 'c1',
        from: 'elongated crescent-shaped yellow fruit', to: 'edible reproductive body of a seed plant',
        witnesses: 2, from_id: '0f3661ee29970d8b150381bddaedd944', to_id: 'b50e2cdc3c59d55edb182276f4d2e91e',
      }],
    } });
  });

  await page.goto(`/explore/entity/${bananaId}?lens=comparison&other=apple`);
  await expect(page.getByLabel('first entity')).toHaveValue('banana');
  await expect(page.getByText('elongated crescent-shaped yellow fruit').first()).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Attested facts', exact: true })).toBeVisible();
  await expect(page.getByText('edible reproductive body of a seed plant')).toBeVisible();

  await page.getByRole('button', { name: 'Swap subjects', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/explore/entity/${appleId}\\?.*other=${bananaId}`));
  await expect(page.getByLabel('first entity')).toHaveValue('apple');
  await expect(page.getByLabel('second entity')).toHaveValue('banana');
  await expect(page.getByText('fruit with red or yellow or green skin')).toBeVisible();
});
