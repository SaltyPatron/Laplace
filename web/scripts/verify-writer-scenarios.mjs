// Run only against an operator-selected desktop build. Every test edition is
// scoped to a new project. Retract only the witness created by this run.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { verifyClaims } from './verify-writer-claims.mjs'
import { verifySignals } from './verify-writer-signals.mjs'
import { verifyLifetime } from './verify-writer-lifetime.mjs'
import { verifyCase } from './verify-writer-cases.mjs'
import { chromium } from 'playwright'
import { readFile } from 'node:fs/promises'
const origin = process.argv[2]
const dev = origin === 'https://dev.hartonomous.com'
if (!dev && !/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)) throw Error('Choose HART-DESKTOP.')
if (dev) assert.ok(process.env.LAPLACE_API_KEY?.startsWith('sk-laplace-'))
const api = origin + (dev ? '/v1/writer' : '/api/floor')
const headers = dev
  ? { authorization: 'Bearer ' + process.env.LAPLACE_API_KEY }
  : { 'X-ScriptWriter': 'desk' }
const browser = await chromium.launch({ channel: 'msedge', headless: true })
const page = await browser.newPage({ viewport: { width: 1470, height: 980 } })
page.setDefaultTimeout(12000)
const errors = []
const report = (e) => errors.push(e.message)
const box = page.locator('dialog')
const click = (name) => page.getByRole('button', { name, exact: true }).click()
const close = () => click('Close')
const open = async (name) => {
  await click('Projects')
  await box.getByText(name, { exact: true }).click()
}
const cut = async (name) => {
  await page.locator('button.cut').click()
  const index = (await box.getByLabel('Cut name').evaluateAll((xs) => xs.map((x) => x.value))).indexOf(name)
  assert.ok(index >= 0)
  await box.locator('button.chip').nth(index).click()
  await click('Open selected cut')
}
const continuity = async () => {
  await page.getByRole('button', { name: /^Continuity/ }).click()
  await box.locator('.accountTrail').waitFor()
}
async function action(path, fn) {
  const r = page.waitForResponse((x) => x.url().split('?')[0] === api + '/editions/' + path, {
    timeout: 120000,
  })
  await fn()
  const res = await r
  if (!res.ok()) throw Error(path + ' ' + res.status() + ' ' + (await res.text()).slice(0, 200))
  return [await res.json(), res.request().postDataJSON()]
}
const inspect = () => action('inspect', () => click('Story timelines'))
function readDatabase(file, args) {
  const result = execFileSync(
    'psql',
    [
      '-X',
      '-w',
      '-qAt',
      '-h',
      'HART-DESKTOP',
      '-d',
      'laplace',
      '-v',
      'ON_ERROR_STOP=1',
      ...Object.entries(args).flatMap(([key, value]) => ['-v', key + '=' + value]),
      '-f',
      fileURLToPath(new URL(file, import.meta.url)),
    ],
    {
      encoding: 'utf8',
      windowsHide: true,
      timeout: 30000,
      env: {
        ...process.env,
        PGCLIENTENCODING: 'UTF8',
        PGOPTIONS: '-c default_transaction_read_only=on -c statement_timeout=15000',
      },
    },
  )
  return JSON.parse(result)
}
function readEvidence(witness, claims, start, finish) {
  // Preserve Unicode endpoints across the Windows psql argument code page.
  return readDatabase('./writer-evidence.sql', {
    witness,
    claims: '{' + claims.join(',') + '}',
    start_hex: Buffer.from(start).toString('hex'),
    finish_hex: Buffer.from(finish).toString('hex'),
  })
}
async function roundTrip([plan, body], check, evidence = false) {
  assert.deepEqual(plan.editions, [])
  const packet = { ...body, expected: plan.ids.at(-1) }
  await click('Editions')
  const [stored] = await action('record', () => click('Record edition in Laplace'))
  const witness = stored.editions.find((e) => e.root === packet.expected)?.witness
  assert.ok(witness, 'missing test edition')
  const path = '/' + packet.project + '/' + witness
  const get = (key) => page.request.get(api + key + path, { headers, maxRedirects: 0, timeout: 120000 })
  try {
    assert.ok(stored.verified && !stored.warning, stored.warning)
    assert.deepEqual(stored.ids, plan.ids)
    assert.deepEqual(
      new Set(stored.records.map((r) => r.claim)),
      new Set([...body.accounts, ...body.languages, body.nodes.length - 1].map((i) => stored.ids[i])),
    )
    const read = await get('/library')
    assert.equal(read.status(), 200)
    const s = await read.json()
    console.log(
      'Read back',
      s.title,
      packet.expected,
      body.nodes.length,
      'nodes',
      packet.accounts.length,
      'accounts',
    )
    const proof = readDatabase('./writer-readback.sql', { root: packet.expected, witness })
    assert.ok(proof.registered)
    assert.equal(proof.accounts, packet.accounts.length)
    assert.deepEqual(
      new Set(proof.lines.map((r) => r.id)),
      new Set(packet.accounts.map((i) => stored.ids[i])),
    )
    await check(s, get, proof.lines, async (verify) => {
      // A separate browser context has no draft or cached projection.
      const fresh = await browser.newPage({ viewport: { width: 1470, height: 980 } })
      try {
        await visit(fresh)
        const button = (name) => fresh.getByRole('button', { name, exact: true }).click()
        await button('Projects')
        await button('Find my editions')
        const restore = fresh.locator('dialog button.pick').filter({ hasText: packet.expected.slice(0, 12) })
        await restore.first().waitFor({ timeout: 30000 })
        assert.match(await restore.first().innerText(), /Restore project/i)
        const response = fresh.waitForResponse((x) => x.url() === api + '/editions/inspect', {
          timeout: 60000,
        })
        await restore.first().click()
        const check = await (await response).json()
        assert.ok(check.verified && check.ids.at(-1) === packet.expected)
        await fresh.locator('dialog[open]').waitFor({ state: 'hidden' })
        await verify(fresh, button)
      } finally {
        await fresh.close()
      }
    })
    if (evidence) {
      const claims = [...new Set(proof.lines.map((row) => row.id))]
      assert.equal(proof.lines.filter((row) => row.mode === 'Denies').length, 3)
      assert.equal(proof.lines.filter((row) => row.citation === 'Interpretation').length, 3)
      assert.ok(!proof.lines.some((row) => row.citation === 'Question'))
      const trace = (start, finish) => readEvidence(witness, claims, start, finish)
      const trail = trace('One-way ticket', 'Pure titanium')
      assert.equal(trail.accounts, 48)
      assert.deepEqual(trail.denials.sort(), ['2016 survey', '2024 knot scan'])
      assert.equal(trace('2016 survey', 'Pure titanium').path, null)
      assert.equal(trace('2024 knot scan', 'Pure titanium').path, null)
      assert.equal(trace('Titanium–antimony particles', 'a metallic Ti–Sb alloy').path, null)
      assert.deepEqual(
        trail.path?.map((l) => l.to),
        ['Dan Cooper', 'D.B. Cooper', 'Black clip-on tie', 'Group 1 samples', 'Pure titanium'],
      )
      assert.equal(new Set(trail.path.map((l) => l.url)).size, 3)
      assert.ok(trail.path.every((l) => claims.includes(l.claim)))
      assert.equal(trace('One-way ticket', 'Boeing').path, null)
      assert.deepEqual(
        trace('Tena Bar bills', 'Diatoms').path?.map((l) => l.to),
        ['Sampled bill', 'Diatoms'],
      )
      console.log(
        'PostgreSQL testimony and paths',
        trail.path.map((l) => l.to).join(' → '),
        '· no employer edge',
      )
    }
  } finally {
    const removed = await page.request.post(api + '/editions/forget?witness=' + witness, {
      headers,
      data: packet,
      maxRedirects: 0,
      timeout: 120000,
    })
    assert.equal(removed.status(), 200)
    assert.ok(!(await removed.json()).editions.some((e) => e.witness === witness))
    assert.equal((await get('/library')).status(), 404)
    assert.equal((await get('/conversations')).status(), 404)
    assert.equal((await get('/readings')).status(), 404)
    assert.equal((await get('/perceptions')).status(), 404)
    assert.deepEqual(readDatabase('./writer-readback.sql', { root: packet.expected, witness }), {
      registered: false,
      accounts: 0,
      lines: [],
    })
    const gone = readEvidence(
      witness,
      packet.accounts.map((i) => stored.ids[i]),
      'One-way ticket',
      'Pure titanium',
    )
    assert.equal(gone.accounts, 0)
    if (evidence) assert.deepEqual(gone, { accounts: 0, path: null, denials: [] })
    console.log('Retracted test edition and verified edition, dialogue, sign and access reads unavailable')
  }
  await close()
}

async function visit(page) {
  page.on('pageerror', report)
  if (dev)
    await page.route(origin + '/v1/**', (r) =>
      r.continue({ headers: { ...r.request().headers(), ...headers } }),
    )
  await page.goto(origin + (dev ? '/writer' : '/'))
  await page.getByText('Hears only').first().waitFor()
}

try {
  await visit(page)
  const entries = box.locator('.sources article')
  const search = box.getByLabel('Search source notes')
  const trail = box.locator('.accountTrail')
  const group = process.argv[3]
  if (group && !['--additional', '--evidence', '--life', '--signals', '--claims'].includes(group))
    throw Error('Unknown case group')
  if (!group || group === '--claims')
    await verifyClaims({ page, open, click, close, box, inspect, roundTrip, readDatabase })
  if (!group || group === '--signals')
    await verifySignals({ page, open, click, close, box, cut, inspect, roundTrip })
  if (!group || group === '--life')
    await verifyLifetime({ page, open, click, close, box, cut, inspect, roundTrip })
  if (!group || group === '--evidence') {
    await open('D.B. Cooper')
    const draft = await inspect()
    const [result, { nodes, accounts }] = draft
    await entries.first().waitFor()
    assert.equal(await entries.count(), 55)
    const triple = (i) => nodes[i].map((n) => nodes[n])
    const claims = accounts.map((i) => triple(nodes[i][2]))
    assert.equal(accounts.length, 48)
    assert.ok(!claims.some((parts) => parts[2].endsWith('?')))
    assert.ok(!claims.some((parts) => parts.some((x) => /Boeing|employer|legal name/.test(x))))
    for (const i of accounts) {
      const [event, verb] = nodes[i]
      const [subject, , object] = triple(nodes[i][2])
      const denied =
        (['2016 survey', '2024 knot scan'].includes(subject) && object === 'Pure titanium') ||
        object === 'a metallic Ti–Sb alloy'
      assert.equal(nodes[verb], denied ? 'Denies' : 'Shows')
      const citation = nodes[event]
        .map((i) => nodes[i])
        .find((a) => Array.isArray(a) && nodes[a[0]] === 'citation')
      assert.ok(citation)
      assert.notEqual(nodes[citation[2]], 'Question')
    }
    const link = (subj, target) =>
      nodes[accounts.map((i) => nodes[i][2]).find((i) => triple(i)[0] === subj && triple(i)[2] === target)]
    const ticket = link('One-way ticket', 'Dan Cooper'),
      alias = link('Dan Cooper', 'D.B. Cooper')
    const worn = link('D.B. Cooper', 'Black clip-on tie'),
      samples = link('Black clip-on tie', 'Group 1 samples')
    const shards = link('Group 1 samples', 'Pure titanium')
    for (const [a, b] of [
      [ticket, alias],
      [alias, worn],
      [worn, samples],
      [samples, shards],
    ])
      assert.equal(result.ids[a[2]], result.ids[b[0]])
    await search.fill('titanium')
    await entries.first().getByRole('button', { name: 'Pure titanium', exact: true }).click()
    assert.equal(await entries.count(), 5)
    assert.match(await box.innerText(), /2016 survey/)
    assert.match(await box.innerText(), /2024 knot scan/)
    assert.match(await box.innerText(), /employer\?/)
    assert.equal(await box.locator('.sources > code').innerText(), result.ids[shards[2]])
    await click('Clear filters')
    await box.getByLabel('Show entries').selectOption({ label: 'Question' })
    assert.equal(await entries.count(), 7)
    assert.match(await box.innerText(), /legal name/)
    await click('Clear filters')
    await search.fill('Tena Bar bills')
    assert.match(await box.innerText(), /\$5,800/)
    assert.match(await box.innerText(), /about \$6,000/)
    const download = page.waitForEvent('download')
    await click('Download notes')
    const notes = await readFile(await (await download).path(), 'utf8')
    assert.match(notes, /PMC7400570/)
    assert.match(notes, /www.fbi.gov/)
    assert.doesNotMatch(notes, /Pure titanium/)
    await click('Clear filters')
    await page.setViewportSize({ width: 390, height: 844 })
    await search.fill('titanium')
    await entries.first().waitFor()
    assert.ok(await box.evaluate((el) => el.scrollWidth <= el.clientWidth + 1), 'sources overflow on a phone')
    await page.setViewportSize({ width: 1470, height: 980 })
    await roundTrip(
      draft,
      async (story) => {
        const cut = story.cuts[0]
        assert.deepEqual(
          cut.scenes.map((s) => s.title),
          [
            'One ticket, two names',
            'An artist’s composite',
            'Two legs of a flight',
            'The tie left behind',
            'Three bundles',
            'A bill under glass',
            'Two shards',
            'What the rescan changed',
            'From dust to biography',
            'An investigation changes course',
          ],
        )
        assert.equal(cut.facts.length, 55)
        assert.equal(cut.scenes.flatMap((s) => s.beats).length, 55)
        assert.equal(new Set(cut.facts.map((f) => f.citation.url)).size, 7)
        assert.equal(
          cut.facts.find((f) => f.target === 'Pure titanium' && f.subject === 'Group 1 samples').citation
            .excerpt,
          'two metallic shards of pure titanium metal',
        )
        assert.equal(cut.facts.filter((f) => f.citation.kind === 'Question' && f.truth === 'Open').length, 7)
        assert.ok(cut.facts.every((f) => cut.scenes.some((sc) => sc.beats.some((b) => b.fact === f.id))))
      },
      true,
    )

    await page
      .getByRole('button', { name: /^World book/ })
      .first()
      .click()
    const url = box.getByLabel('Source link (HTTPS)')
    const original = await url.inputValue()
    await url.fill('javascript:void(0)')
    await click('Save entry')
    assert.ok(await url.evaluate((el) => !el.validity.valid))
    await url.fill(original)
    await box.getByLabel('Page, section or date').fill('Ticket caption · second reading')
    await click('Save entry')
    const [amended, changed] = await inspect()
    assert.notEqual(amended.ids.at(-1), result.ids.at(-1))
    assert.equal(changed.accounts.length, 47)
    await entries.first().waitFor()
    assert.match(await entries.first().innerText(), /edited account awaits review/i)
    await close()
    await click('Confirm linked account')
    const [reviewed, confirmed] = await inspect()
    assert.equal(confirmed.accounts.length, 48)
    assert.notEqual(reviewed.ids.at(-1), result.ids.at(-1))
    await close()
    console.log('Citation correction held until review, unsafe link rejected')
    await open('Nine Minutes Late')
    await continuity()
    await box.getByLabel('Follow a performer').selectOption({ label: 'Ben' })
    assert.match(await trail.innerText(), /Ben first receives an account at Talkback/)
    assert.match(await trail.innerText(), /Hears only/)
    assert.match(await trail.innerText(), /Conflicting accounts/)
    await close()
    await click('Export')
    await box.getByLabel('Perspective').selectOption({ label: 'Ben · handout' })
    await box.getByLabel('Stop at the selected beat').uncheck()
    for (const label of [
      'Fountain',
      'Markdown',
      'Prose',
      'Plain text',
      'Final Draft',
      'ChordPro',
      'Cue sheet',
    ]) {
      await box.getByLabel('Output').selectOption({ label })
      const view = await box.locator('pre').innerText()
      assert.doesNotMatch(view, /Room 306|Il treno|The train left at nine/)
      assert.ok(view.length > 10)
      if (label === 'Markdown') assert.match(view, /She says it left at nine/)
    }
    await close()
    await roundTrip(await inspect(), async (story, get, lines) => {
      const mutedCut = lines.filter((l) => l.cut === 'Talkback muted')
      assert.deepEqual(
        mutedCut.map((l) => l.mode),
        ['Says', 'Retells', 'Denies'],
      )
      assert.equal(mutedCut[1].source, mutedCut[0].id)
      const corrected = lines.filter((l) => l.cut === 'The correction')
      assert.deepEqual(
        corrected.map((l) => l.mode),
        ['Says', 'Retells', 'Retells', 'Denies', 'Retells'],
      )
      assert.equal(corrected.at(-1).source, corrected[3].id)
      assert.equal(story.cuts.length, 3)
      const response = await get('/conversations')
      assert.equal(response.status(), 200)
      const conversations = await response.json()
      function line(cut, prefix) {
        const l = conversations
          .filter((c) => c.cut === cut)
          .flatMap((c) => c.lines)
          .find((l) => l.text.startsWith(prefix))
        assert.ok(l, cut + ' ' + prefix)
        return l
      }
      const first = 'The broadcast',
        host = 'The conductor puts',
        last = 'The correction'
      const tess = line(first, 'She says')
      assert.equal(tess.source, line(first, 'Il treno').id)
      assert.equal(line(first, host).source, tess.id)
      const muted = line('Talkback muted', host)
      assert.deepEqual([muted.account, muted.source, muted.context], [null, null, null])
      assert.equal(line(last, 'Our caller').source, line(last, 'No. At nine').id)
      assert.equal(line(last, 'No. At nine').account, 'Denies')
    })
    await cut('Talkback muted')
    await continuity()
    assert.match(await trail.innerText(), /1 held for review/)
    console.log('Radio · source IDs and denial retained, unsupported relay missing, handout checks passed')
    await close()
  }
  if (!group || group === '--additional') {
    await open('After the Encore')
    const tracks = async (tick) => {
      await click('Production')
      await click('Tracks')
      await box.getByLabel('Timeline tick').fill(String(tick))
    }
    await tracks(1)
    assert.match(await box.innerText(), /Hazel · Holds Brass key/)
    await box.getByLabel('Timeline tick').fill('2')
    assert.doesNotMatch(await box.innerText(), /No earlier record/)
    await close()
    await click('Export')
    await box.getByLabel('Perspective').selectOption('director')
    await box.getByLabel('Output').selectOption({ label: 'Spotting sheet' })
    assert.match(await box.locator('pre').innerText(), /84 BPM/)
    await close()
    await roundTrip(await inspect(), verifyCase)
    await cut('Missing handoff')
    await tracks(2)
    assert.match(await box.innerText(), /No earlier record of holding this item/)
    await close()
    console.log('Music and alternate prop history passed')
    await open('The Blue Carbuncle')
    const doyle = await inspect()
    await entries.first().waitFor()
    assert.equal(await entries.count(), 5)
    await entries.first().getByRole('button', { name: 'Blue carbuncle', exact: true }).click()
    assert.equal(await entries.count(), 2)
    assert.match(await box.innerText(), /John Horner/)
    assert.match(await box.innerText(), /James Ryder/)
    await roundTrip(doyle, verifyCase)
    await click('Export')
    await box.getByLabel('Perspective').selectOption({ label: 'Newspaper reader · handout' })
    await box.getByLabel('Stop at the selected beat').uncheck()
    const press = await box.locator('pre').innerText()
    assert.match(press, /charge against the plumber/)
    assert.doesNotMatch(press, /geese|Holmes expects/)
    await close()
    await open('The Amber Scarf')
    await continuity()
    assert.match(await trail.innerText(), /2 original accounts/)
    assert.match(await trail.innerText(), /2 retellings/)
    assert.match(await trail.innerText(), /Conflicting accounts/)
    await close()
    await roundTrip(await inspect(), verifyCase)
    await open('The Clock in Flat Six')
    await continuity()
    assert.match(await trail.innerText(), /Conflicting accounts/)
    await close()
    const burglary = await inspect()
    const [, file] = burglary
    assert.equal(file.accounts.length, 5)
    await entries.first().waitFor()
    await search.fill('Envelope 6')
    assert.equal(await entries.count(), 3)
    assert.match(await box.innerText(), /Research question only/i)
    await roundTrip(burglary, verifyCase)
    for (const title of ['The Flood Register', 'Last Transmission']) {
      await open(title)
      await roundTrip(await inspect(), verifyCase)
    }
    await open('The Borrowed Name')
    for (const [modifier, expected] of [
      ['100', 'passed'],
      ['-100', 'failed'],
    ]) {
      await click('Roll check')
      await box.getByLabel('Modifier').fill(modifier)
      await box.getByLabel('On success').fill('Kept a foothold.')
      await box.getByLabel('On failure').fill('Lost a foothold.')
      await box.getByRole('button', { name: 'Sael' }).click()
      await click('Roll d20 & record')
      const [, check] = await inspect()
      const last = check.accounts
        .map((i) => check.nodes[check.nodes[i][2]].map((n) => check.nodes[n]))
        .filter((parts) => parts[2] === 'Perception')
        .at(-1)
      assert.equal(last[1], expected)
      await close()
    }
    await click('Export')
    await box.getByLabel('Perspective').selectOption({ label: 'Sael · handout' })
    await box.getByLabel('Stop at the selected beat').uncheck()
    assert.doesNotMatch(await box.locator('pre').innerText(), /foothold/)
    await box.getByLabel('Perspective').selectOption({ label: 'Nix · handout' })
    await box.getByLabel('Stop at the selected beat').uncheck()
    assert.match(await box.locator('pre').innerText(), /Kept a foothold/)
    assert.match(await box.locator('pre').innerText(), /Lost a foothold/)
    await close()
    await roundTrip(await inspect(), verifyCase)
    console.log('Published text, mistaken identity, custody gap, witnessed rolls and private handouts passed')
  }
  assert.deepEqual(errors, [])
} finally {
  await browser.close()
}
