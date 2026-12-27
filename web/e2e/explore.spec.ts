import { test, expect } from '@playwright/test';
import { stubApi } from './fixtures/api';
import { entityResponse } from './fixtures/entity';

const WHALE_ID = '11111111111111111111111111111111';

function browseResponse(query: string, hits: unknown[]) {
  return {
    object: 'laplace.explore.browse',
    query,
    hits,
    receipt: {
      query_root_id_hex: WHALE_ID,
      query_member_ids_hex: [WHALE_ID],
      candidate_names: hits.length,
      candidate_capacity: 2048,
      candidate_truncated: false,
      matched_entities: hits.length,
      returned: hits.length,
      offset: 0,
      limit: 50,
      elapsed_us: 731,
    },
  };
}

test.beforeEach(async ({ page }) => { await stubApi(page); });

test('Look up opens knowledge search, with Sources one rail link away and old warehouse links kept', async ({ page }) => {
  await page.goto('/explore');
  await expect(page.getByRole('heading', { name: 'Knowledge', level: 2 })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByRole('textbox', { name: 'Search knowledge' })).toBeVisible();
  const rail = page.getByRole('navigation', { name: 'Primary navigation' }).first();
  await expect(rail.getByRole('link', { name: 'Search', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(rail.getByRole('link', { name: 'Highway', exact: true })).toBeVisible();

  await rail.getByRole('link', { name: 'Sources', exact: true }).click();
  await expect(page).toHaveURL('/explore/sources');
  await expect(page.getByRole('heading', { name: 'Sources', level: 2 })).toBeVisible();
  await expect(rail.getByRole('link', { name: 'Sources', exact: true })).toHaveAttribute('aria-current', 'page');

  // A saved warehouse address that names a source opens the same source in Sources.
  await page.goto('/explore/warehouse?source=wordnet');
  await expect(page).toHaveURL('/explore/sources?source=wordnet');
});

test('Browse returns a canonical result set instead of silently choosing one entity', async ({ page }) => {
  await page.route('**/v1/explore/browse?**', async (route) => {
    await route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify(browseResponse('Hikaru', [
        {
          id_hex: WHALE_ID,
          label: 'Nakamura, Hikaru',
          tier: 2,
          type: 'Chess_Player',
          matched_name_id_hex: '22222222222222222222222222222222',
          match_kind: 'name',
          rating: 1500,
          rd: 120,
          eff_mu: 1260,
          witnesses: 42,
        },
        {
          id_hex: '33333333333333333333333333333333',
          label: 'Hikaru',
          tier: 2,
          type: 'Word',
          matched_name_id_hex: '33333333333333333333333333333333',
          match_kind: 'surface',
          rating: null,
          rd: null,
          eff_mu: null,
          witnesses: 0,
        },
      ])),
    });
  });

  await page.goto('/explore');
  await page.getByRole('textbox', { name: 'Search knowledge' }).fill('Hikaru');
  await page.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/[?&]q=Hikaru/);

  await expect(page.getByRole('link', { name: 'Nakamura, Hikaru' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Hikaru', exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: '2 of 2 loaded results for “Hikaru”' })).toBeVisible();
  // The browse receipt (timing and bounds) stays available under the read scope.
  await page.getByText('Search read scope', { exact: true }).click();
  await expect(page.getByText('"elapsed_us": 731')).toBeVisible();

  // Selecting a result keeps the collection and shows the subject beside it; it opens as a page on request.
  await page.getByRole('link', { name: 'Nakamura, Hikaru' }).click();
  await expect(page).toHaveURL(new RegExp(`[?&]selected=${WHALE_ID}`));
  await expect(page.getByRole('link', { name: 'Hikaru', exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'Open as a page' }).click();
  await expect(page).toHaveURL(`/explore/entity/${WHALE_ID}`);
});

test('Results and detail take turns when the workspace is too narrow for two panes', async ({ page }) => {
  // 868px is a laptop window beside the rail: two panes there left the results about 230px wide.
  await page.setViewportSize({ width: 868, height: 1000 });
  await page.route('**/v1/explore/browse?**', (route) => route.fulfill({
    contentType: 'application/json',
    body: JSON.stringify(browseResponse('Hikaru', [{
      id_hex: WHALE_ID, label: 'Nakamura, Hikaru', tier: 2, type: 'Chess_Player',
      matched_name_id_hex: '22222222222222222222222222222222', match_kind: 'name',
      rating: 1500, rd: 120, eff_mu: 1260, witnesses: 42,
    }])),
  }));
  await page.goto('/explore?q=Hikaru');
  const results = page.locator('[data-collection-master]');
  await expect(page.getByRole('link', { name: 'Nakamura, Hikaru' })).toBeVisible();
  const workspace = await page.getByRole('region', { name: 'Knowledge results and detail' }).boundingBox();
  expect((await results.boundingBox())!.width).toBeGreaterThan(workspace!.width * 0.9);
  await expect(page.locator('[data-collection-detail]')).toBeHidden();

  await page.getByRole('link', { name: 'Nakamura, Hikaru' }).click();
  await expect(results).toBeHidden();
  await page.getByRole('button', { name: 'Back to results' }).click();
  await expect(page.getByRole('link', { name: 'Nakamura, Hikaru' })).toBeVisible();
});

test('Browse exposes capacity truncation as an execution bound the user can expand', async ({ page }) => {
  let seenCapacity = '';
  await page.route('**/v1/explore/browse?**', async (route) => {
    const url = new URL(route.request().url());
    seenCapacity = url.searchParams.get('capacity') ?? '';
    const result = browseResponse('Hikaru', [{
      id_hex: WHALE_ID,
      label: 'Nakamura, Hikaru',
      tier: 2,
      type: 'Chess_Player',
      matched_name_id_hex: '22222222222222222222222222222222',
      match_kind: 'name',
      rating: 1500,
      rd: 120,
      eff_mu: 1260,
      witnesses: 42,
    }]);
    result.receipt.candidate_names = Number(seenCapacity || 2048);
    result.receipt.candidate_capacity = Number(seenCapacity || 2048);
    result.receipt.candidate_truncated = true;
    await route.fulfill({ contentType: 'application/json', body: JSON.stringify(result) });
  });

  await page.goto('/explore?q=Hikaru');
  await expect(page.getByRole('button', { name: 'Expand entity frontier' })).toBeVisible();
  await page.getByRole('button', { name: 'Expand entity frontier' }).click();
  await expect(page).toHaveURL(/capacity=4096/);
  await expect.poll(() => seenCapacity).toBe('4096');
});

test('Browse does not promote an absent surface to an entity result', async ({ page }) => {
  await page.route('**/v1/explore/browse?**', async (route) => {
    await route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify(browseResponse('unheld', [])),
    });
  });

  await page.route('**/v1/query/shapes', route => route.fulfill({ json: { shapes: [] } }));
  await page.goto('/explore?q=unheld');
  await expect(page.getByText('No matches returned by the selected methods within their read limits.')).toBeVisible();
  await expect(page.getByRole('link', { name: 'unheld' })).toHaveCount(0);
  await expect(page.locator('[data-claim-id]')).toHaveCount(0);
});

test('legacy free-form resolve routes through Browse', async ({ page }) => {
  await page.goto('/explore/resolve/Sodium%20Chloride');
  await expect(page).toHaveURL('/explore?q=Sodium+Chloride');
});

test('Not-found decomposition keeps tier-2 word constituents visible', async ({ page }) => {
  const sodiumId = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
  const chlorideId = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';
  await page.route('**/v1/explore/notfound?**', async (route) => {
    await route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({
        reference: 'Sodium Chloride',
        word_id_hex: 'cccccccccccccccccccccccccccccccc',
        exists: false,
        coord: [0, 0, 0, 1],
        decomposition: [
          { ordinal: 0, id_hex: 'dddddddddddddddddddddddddddddddd', label: 'S', tier: 0, text_offset: 0, text_length: 1 },
          { ordinal: 1, id_hex: sodiumId, label: 'Sodium', tier: 2, text_offset: 0, text_length: 6 },
          { ordinal: 2, id_hex: chlorideId, label: 'Chloride', tier: 2, text_offset: 7, text_length: 8 },
          { ordinal: 3, id_hex: 'cccccccccccccccccccccccccccccccc', label: 'Sodium Chloride', tier: 3, text_offset: 0, text_length: 15 },
        ],
        neighbors: [],
        suggestions: [],
        did_you_mean: null,
      }),
    });
  });

  await page.goto('/explore/notfound/Sodium%20Chloride');
  await expect(page.getByRole('link', { name: 'Sodium', exact: true })).toHaveAttribute('href', '/explore/resolve/Sodium');
  await expect(page.getByRole('link', { name: 'Chloride', exact: true })).toHaveAttribute('href', '/explore/resolve/Chloride');
  await expect(page.getByRole('link', { name: 'Sodium Chloride', exact: true })).toHaveCount(0);
});

test('Placement lens mounts the glome canvas, and old ?detail=glome links open it', async ({ page }) => {
  const childId = '55555555555555555555555555555555';
  const whale = entityResponse({ id_hex: WHALE_ID, label: 'whale', tier: 1,
    constituents: [{ ordinal: 1, child_id_hex: childId, child_label: 'w', run_length: 1, flags: 0 }] });
  Object.assign(whale.entity, {
    physicalities: [{ type: 1, x: 0.2, y: 0.3, z: 0.4, m: 0.5, radius: 0.8, n_constituents: 1 }],
    realized_vertices: [{ ordinal: 1, child_id_hex: childId, child_label: 'w', child_tier: 0, x: 0.6, y: 0.2, z: 0.3, m: 0.71, radius: 1 }],
  });
  await page.route(url => url.pathname === `/v1/explore/entities/${WHALE_ID}`,
    route => route.fulfill({ json: whale }));

  await page.goto(`/explore/entity/${WHALE_ID}?detail=glome`);
  await expect(page.getByRole('heading', { name: 'whale', level: 1 })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByRole('tab', { name: 'Placement', exact: true })).toHaveAttribute('aria-selected', 'true');
  const panes = page.getByRole('tabpanel', { name: 'Placement' }).locator('canvas');
  await expect(panes).toHaveCount(1, { timeout: 15_000 });
  await expect(panes.first()).toBeVisible();
});

test('Gated expand shows GatePrompt when billing bypass is off', async ({ page }) => {
  test.skip(process.env.LAPLACE_BILLING_BYPASS !== 'false', 'requires an endpoint with LAPLACE_BILLING_BYPASS=false');
  await page.goto(`/explore/entity/${WHALE_ID}`);
  await expect(page.getByRole('button', { name: /Unlock \(inspect\)/ })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(/inspect/i)).toBeVisible();
});


test('Storage Proof selects the emitted root and renders its exact packed composition', async ({ page }) => {
  const rootId = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
  const aId = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';
  const bId = 'cccccccccccccccccccccccccccccccc';
  const receipt = '0123456789abcdef0123456789abcdef';

  await page.route('**/v1/explore/storage-proof', async (route) => {
    await route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({
        text: 'aa',
        root_id_hex: rootId,
        // Deliberately points at a collapsed parser wrapper that is not emitted.
        // The UI must select by the emitted root identity instead.
        natural_unit_ordinal: 99,
        atom_window: 0x110000,
        perfcache_receipt_hex: receipt,
        database_perfcache_receipt_hex: null,
        database_perfcache_error: 'database receipt probe unavailable in fixture',
        perfcache_aligned: null,
        invariants: [
          { key: 'root', label: 'Root is the emitted composition', passed: true, observed: rootId },
        ],
        nodes: [
          {
            ordinal: 1, parent_ordinal: 7, id_hex: aId, label: 'a', tier: 0,
            atom: 97, ducet_rank: 1234, text_offset: 0, text_length: 1,
            x: 0.6, y: 0.2, z: 0.3, m: 0.7141428429, radius: 1,
            hilbert_hex: '11111111111111111111111111111111',
            packed_vertices: [], realized_vertices: [],
          },
          {
            ordinal: 2, parent_ordinal: 7, id_hex: bId, label: 'a', tier: 0,
            atom: 97, ducet_rank: 1234, text_offset: 1, text_length: 1,
            x: -0.2, y: 0.7, z: 0.4, m: 0.5567764363, radius: 1,
            hilbert_hex: '22222222222222222222222222222222',
            packed_vertices: [], realized_vertices: [],
          },
          {
            ordinal: 7, parent_ordinal: null, id_hex: rootId, label: 'aa', tier: 2,
            atom: null, ducet_rank: null, text_offset: 0, text_length: 2,
            x: 0.2, y: 0.45, z: 0.35, m: 0.6354596396, radius: 0.8845903,
            hilbert_hex: '33333333333333333333333333333333',
            packed_vertices: [
              {
                vertex: 1, logical_ordinal: 1,
                x: 1.0000000000000002, y: 1.0000000000000004,
                z: 1.0000000000000007, m: 1,
                child_id_hex: aId, child_label: 'a', child_tier: 0,
                run_length: 1, said: 0, outcome: 0, position: 0, spare: 0,
              },
              {
                vertex: 2, logical_ordinal: 2,
                x: 1.000000000000001, y: 1.0000000000000013,
                z: 1.0000000000000016, m: 1,
                child_id_hex: bId, child_label: 'a', child_tier: 0,
                run_length: 1, said: 0, outcome: 0, position: 0, spare: 0,
              },
            ],
            realized_vertices: [
              { ordinal: 1, child_id_hex: aId, child_label: 'a', child_tier: 0, x: 0.6, y: 0.2, z: 0.3, m: 0.7141428429, radius: 1 },
              { ordinal: 2, child_id_hex: bId, child_label: 'a', child_tier: 0, x: -0.2, y: 0.7, z: 0.4, m: 0.5567764363, radius: 1 },
            ],
          },
        ],
      }),
    });
  });

  await page.route(`**/v1/explore/entities/${rootId}/preview`, async (route) => {
    await route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({
        id_hex: rootId,
        label: 'aa',
        tier: 2,
        type: 'Content',
        exists: false,
        evidence_count: 0,
        preview_facts: [],
      }),
    });
  });

  await page.goto('/proof?q=aa');

  await expect(page.getByRole('heading', { name: 'Selected storage address' })).toBeVisible();
  await expect(page.getByTitle(rootId).first()).toBeVisible();
  await expect(page.getByText('Select a node from the composition walk.')).toHaveCount(0);
  await expect(page.getByText('212-bit carrier inspection')).toBeVisible();
  await expect(page.getByText('Realized constituent curve')).toBeVisible();
  await expect(page.getByText('UNVERIFIED — database ROM receipt unavailable')).toBeVisible();
  await expect(page.getByText('database receipt probe unavailable in fixture')).toBeVisible();

  const vertexButtons = page.getByRole('button', { name: /v\d+ · ord/ });
  await expect(vertexButtons).toHaveCount(2);

  // The proof page owns five independent WebGL evidence panes:
  // placement, carrier, realized curve, legacy distribution, canonical distribution.
  await expect(page.locator('canvas')).toHaveCount(5, { timeout: 15_000 });
});

test('proof comparison preserves spaces, shows shared IDs and inspects a repeated run', async ({page}) => {
  const seen:string[] = [];
  await page.route('**/v1/explore/storage-proof', route => {
    const text = route.request().postDataJSON().text as string;
    seen.push(text);
    const id = (c:string) => c.codePointAt(0)!.toString(16).padStart(32,'0');
    const root = text.includes('b') ? 'e'.repeat(32) : 'd'.repeat(32);
    const leaves = [...text].map((label,i) => ({
      ordinal:i+1, parent_ordinal:9, id_hex:id(label), label, tier:0, atom:label.codePointAt(0),
      ducet_rank:1, text_offset:i,text_length:1,x:1,y:0,z:0,m:0,radius:1,hilbert_hex:id(label),
      packed_vertices:[],realized_vertices:[],
    }));
    const realized = leaves.map(node => ({...node,child_id_hex:node.id_hex,child_label:node.label,child_tier:0}));
    const packed = realized.filter((v,i) => !i || realized[i-1].child_id_hex !== v.child_id_hex)
      .map((v,i) => ({...v,vertex:i+1,logical_ordinal:v.ordinal,run_length:realized[v.ordinal]?.child_id_hex === v.child_id_hex ? 2 : 1,said:0,outcome:0,position:0,spare:0}));
    return route.fulfill({json:{text,root_id_hex:root,natural_unit_ordinal:9,atom_window:1114112,
      perfcache_receipt_hex:WHALE_ID,invariants:[{key:'sample',label:'Sample invariant',passed:false,observed:'fixture failure'}],
      nodes:[...leaves,{...leaves[0],ordinal:9,parent_ordinal:null,atom:null,tier:2,id_hex:root,label:text,text_length:text.length,
        packed_vertices:packed,realized_vertices:realized}],
    }});
  });
  await page.goto('/proof?q=+aa+');
  await page.getByText('Inspect failed check').click();
  await expect(page.getByText(/Check sample/)).toBeVisible();
  await page.getByRole('button',{name:/v2 · ord 2/}).click();
  await page.getByText('Inspect logical run (2)').click();
  await expect(page.getByText(/Matches packed child/)).toHaveCount(2);
  await page.getByText('Use as baseline').click();
  await page.getByLabel('Prompt / surface').fill(' ab ');
  await page.getByRole('button',{name:'Compute text proof'}).click();
  await expect(page.getByText('Added IDs (2)')).toBeVisible();
  await expect(page.getByText('Shared IDs (2)')).toBeVisible();
  await expect(page.getByText('Removed IDs (1)')).toBeVisible();
  expect(seen.at(-1)).toBe(' ab ');
});
