// From web/, set LAPLACE_API_URL to the local development API and supply
// LAPLACE_OPERATOR_TOKEN. Only read requests go to the actual serving databases.
import { createServer } from 'vite';
import { chromium } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import assert from 'node:assert/strict';

const endpoint = new URL(process.env.LAPLACE_API_URL);
assert.equal(endpoint.hostname, '127.0.0.1');
assert.equal(endpoint.href, endpoint.origin + '/');
const token = process.env.LAPLACE_OPERATOR_TOKEN;
assert(token, 'A local operator token is required');
const headers = { 'X-Laplace-Operator-Token': token, 'X-Laplace-Request': '1' };

async function request(path) {
  const res = await fetch(endpoint.origin + '/v1/admin/ingest/' + path, { headers, redirect: 'error' });
  assert(res.ok, path.split('?')[0] + ' status ' + res.status);
  return res.json();
}

// Render the product component with the same imports, router, client and styles.
const journal = `<!doctype html><html lang="en"><head><meta charset="UTF-8"><title>Laplace</title></head>
<body><main id="root"></main><script type="module">
  import React from 'react';
  import { createRoot } from 'react-dom/client';
  import { BrowserRouter } from 'react-router-dom';
  import { IngestJournal } from '/src/admin/IngestJournal.tsx';
  import '/src/ui/layers.css';
  import '/src/ui/theme.css';
  createRoot(document.querySelector('#root')).render(
    React.createElement(BrowserRouter, null, React.createElement(IngestJournal)));
</script></body></html>`;

const component = {
  name: 'journal-live',
  configureServer(server) {
    server.middlewares.use(async (req, res, next) => {
      if (req.url.split('?')[0] !== '/journal-check') return next();
      res.setHeader('Content-Type', 'text/html');
      res.end(await server.transformIndexHtml(req.url, journal));
    });
  },
};

const current = await request('runs?all=true');
const linked = await request('runs?all=true&linked=true');
const catalog = await request('sources');
assert.equal(catalog.registration_issue, null);
assert(current.rows.every(run => run.substrate_generation));
const byWitness = new Map();
for (const entry of catalog.entries) {
  assert.equal(entry.kind, 'recipe_source');
  for (const id of entry.registered_witness_ids) {
    assert(!byWitness.has(id), 'Conflicting source for witness ' + id);
    byWitness.set(id, entry.name);
  }
}
const earlier = linked.rows.filter(run => !run.substrate_generation);
assert(!earlier.some(run => !run.source_id || run.status === 'running'));
const completed = earlier.filter(run => run.status === 'completed');
for (const run of completed) assert.equal(byWitness.get(run.source_id), run.source_name);
console.log('Sources', catalog.entries.length, 'registered witnesses', byWitness.size,
  'current runs', current.rows.length, 'earlier receipts', earlier.length);
const latest = new Map();
for (const run of linked.rows) if (!latest.has(run.source_id)) latest.set(run.source_id, run);
const stable = completed.filter(run => run.files_done > 0 && latest.get(run.source_id) === run);
assert(stable.length, 'A witness with a completed historical receipt and files is required');
const identity = process.env.LAPLACE_JOURNAL_WITNESS ??
  stable.reduce((a, b) => a.files_done > b.files_done ? a : b).source_id;
assert.match(identity, /^[0-9a-f]{32}$/);
const filtered = await request('runs?linked=true&source_id=' + identity + '&limit=1');
const selected = filtered.rows[0];
assert.equal(selected.run_id, latest.get(identity).run_id);
assert.equal(selected.status, 'completed');
const files = await request('runs/' + selected.run_id + '/files?linked=true&all=true');
assert.equal(files.truncated_at, null);
assert.equal(files.rows.length, selected.files_done);
assert(files.rows.every(file => file.run_id === selected.run_id));
console.log('Selected', selected.source_name, files.rows.length, 'files');

const web = await createServer({ server: { host: '127.0.0.1', port: 0, strictPort: true }, plugins: [component] });
let browser;
try {
  await web.listen();
  const url = 'http://127.0.0.1:' + web.httpServer.address().port;
  browser = await chromium.launch({ channel: process.env.LAPLACE_BROWSER ?? 'msedge', headless: true });
  const page = await browser.newPage({ viewport: { width: 1366, height: 900 } });
  await page.route('**/*', async route => {
    const r = route.request();
    if (!r.url().startsWith(url + '/')) return route.abort();
    if (!r.url().startsWith(url + '/v1/')) return route.continue();
    if (r.method() !== 'GET') return route.abort();
    return route.continue({ headers: { ...r.headers(), ...headers } });
  });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.setDefaultTimeout(90000);
  await page.goto(url + '/journal-check?source_id=' + identity);
  await page.getByLabel('Include earlier receipts for present witnesses').click();
  const details = page.getByRole('button', { name: 'File receipts', exact: true }).first();
  await details.waitFor();
  assert.equal(new URL(page.url()).searchParams.get('linked'), 'true');
  await page.reload();
  await details.click();
  const history = page.getByRole('region', { name: 'File history', exact: true });
  await history.waitFor();
  const [response] = await Promise.all([
    page.waitForResponse(r => r.url().includes('/files?') && r.url().includes('all=true')),
    page.locator('label').filter({ hasText: /^FilesAll/ }).locator('select').selectOption('all'),
  ]);
  assert(response.ok() && response.url().includes(selected.run_id));
  await history.getByText('All matching file receipts.').waitFor();
  if (files.rows.some(file => file.status === 'running'))
    await page.getByText('This run ended with unfinished file receipts.', { exact: false }).waitFor();

  // Large responses can exceed the browser inspector cache. Compare what
  // the operator actually exports, including every position and field.
  const [download] = await Promise.all([
    page.waitForEvent('download'),
    history.getByRole('button', { name: 'Export received response' }).click(),
  ]);
  const exported = JSON.parse(await readFile(await download.path(), 'utf8'));
  assert.equal(exported.rows.length, files.rows.length);
  for (const [i, entry] of exported.rows.entries()) {
    assert.equal(entry.response_ordinal, i + 1);
    assert.deepEqual(entry.value, files.rows[i]);
  }
  assert.deepEqual(errors, []);
  console.log('Verified every exported field and row ordinal for', exported.rows.length, 'receipts.');
} finally {
  if (browser) await browser.close();
  await web.close();
}
