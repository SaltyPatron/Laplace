// Run under the enrolled dev verification wrapper. The two disposable keys
// belong to the same tenant. Credentials are restricted to the selected desktop API.
import { chromium } from 'playwright'
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'

const origin = process.argv[2]
if (origin !== 'https://dev.hartonomous.com' && !/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)) throw Error('Choose the desktop candidate.')
const keys = [process.env.LAPLACE_API_KEY, process.env.LAPLACE_WRITER_SECOND_KEY]
assert.ok(keys.every(k => k?.startsWith('sk-laplace-')) && keys[0] !== keys[1])
const api = origin + '/v1/writer'
const auth = k => ({ authorization: 'Bearer ' + k })
const req = (url, key, data) => fetch(api + url, {
  method: data ? 'POST' : 'GET', redirect: 'error',
  headers: { ...auth(key), 'Content-Type': 'application/json' }, body: data ? JSON.stringify(data) : undefined,
})
const browser = await chromium.launch({ channel: 'msedge', headless: true })
const errors = []
let page, witness, packet
const click = name => page.getByRole('button', {name, exact:true}).click()
const beat = n => page.getByLabel('Beat ' + n, {exact:true})
async function fresh() {
  page = await browser.newPage({viewport:{width:1500,height:1010}})
  page.setDefaultTimeout(12000)
  page.on('pageerror', e => errors.push(e.message))
  await page.route(origin + '/v1/**', r => r.continue({headers:{...r.request().headers(), ...auth(keys[0])}}))
  await page.goto(origin + '/writer')
  await page.getByText('Hears only').first().waitFor()
}
async function action(path, fn) {
  const response = page.waitForResponse(r => r.url().split('?')[0] === api + path, {timeout:100000})
  await fn()
  const r = await response
  if (!r.ok()) throw Error(path + ' ' + r.status() + ' ' + (await r.text()).slice(0,250))
  return [await r.json(), r.request().postDataJSON()]
}
try {
  assert.equal((await fetch(api + '/library')).status,401)
  for (const key of keys) {
    const response = await req('/library', key)
    assert.equal(response.status,200,'credential check: ' + response.status)
    assert.deepEqual(await response.json(), [])
  }
  const word = await req('/choices/sense?q=dog', keys[0])
  assert.ok((await word.json()).some(r => r.parts.join('/') === 'dog/eng/i46360'))
  const languages = await req('/choices/language?q=Ital', keys[0])
  assert.ok((await languages.json()).some(r => r.label === 'Italian' && r.parts[0] === 'ita'))
  await fresh()
  const changed = 'A bell rings. 犬 & café\n' + randomUUID()
  await beat(2).fill(changed)
  await click('Production')
  await page.getByLabel('Alternate take name').fill('Understudy')
  await click('Fork through selected beat')
  await page.locator('dialog').getByRole('button',{name:/Take 1/}).first().click()
  await click('Audio')
  await click('Add cue')
  await page.locator('dialog').getByLabel('Cue title').fill('Bell variation')
  await click('Close')
  const [plan, body] = await action('/editions/inspect', () => click('Story timelines'))
  assert.equal(plan.verified,false)
  assert.deepEqual(plan.editions,[])
  packet = {...body, expected:plan.ids.at(-1)}
  await click('Editions')
  const [edition] = await action('/editions/record', () => click('Record edition in Laplace'))
  witness = edition.editions[0]?.witness
  assert.ok(!edition.warning, edition.warning)
  assert.ok(witness && edition.verified && edition.editions[0].root === packet.expected)
  assert.deepEqual(new Set(edition.records.map(r => r.claim)),
    new Set([...packet.accounts,...packet.languages,packet.nodes.length-1].map(i=>edition.ids[i])))
  console.log('Recorded',packet.expected,witness,edition.ids.length,'nodes')
  const address = '/' + packet.project + '/' + witness
  const forget = '/editions/forget?witness=' + witness
  assert.deepEqual(await (await req('/library', keys[1])).json(),[])
  for (const path of ['/library','/conversations','/readings','/perceptions'])
    assert.equal((await req(path+address,keys[1])).status,404)
  assert.equal((await req(forget,keys[1],packet)).status,400)
  const [access] = await action('/perceptions'+address, () => click('Trace experience in Laplace'))
  const atGate = (name,beat) => access.find(r=>r.cut==='The bluff' && r.scene==='The west gate' && r.reader===name && r.beat===beat)
  assert.equal(atGate('Nix',3).reception,'Hears only')
  assert.equal(atGate('Nix',3).words,null)
  assert.equal(atGate('Sael',3).reception,'Speaks')
  assert.equal(atGate('Sael',3).words,'Sáren vel. Ithal en var?')
  assert.equal(atGate('Sael',1).reception,'Private')
  assert.equal(atGate('Sael',1).relation,null)
  assert.equal(atGate('Nix',2).words,changed)
  await click('Hide experience')
  console.log('Laplace independently withheld the private disguise and undeciphered line')
  const [dialogue] = await action('/conversations'+address, () => click('Read dialogue from Laplace'))
  const lines = dialogue.filter(c => c.cut === 'The bluff').flatMap(c => c.lines)
  const bluff = lines.find(l=>l.text.includes('grew up with humans'))
  assert.equal(bluff.speaker,'Marcos Feradar')
  assert.ok(lines.some(l=>l.account==='Retells' && l.source===bluff.id))
  console.log('Cross-principal list, source, dialogue and forget denied. Persona and retelling confirmed.')
  await page.close()
  await fresh()
  assert.notEqual(await beat(2).inputValue(), changed)
  await click('Projects')
  const [list] = await action('/library', () => click('Find my editions'))
  assert.equal(list.length,1)
  assert.equal(list[0].witness,witness)
  const [readback] = await action('/editions/inspect', () => page.getByRole('button',{name:/Restore project/}).click())
  assert.ok(readback.verified && readback.ids.at(-1) === packet.expected)
  await page.locator('dialog[open]').waitFor({state:'hidden'})
  assert.equal(await beat(2).inputValue(),changed)
  await click('Production')
  await page.locator('dialog').getByText('Understudy',{exact:false}).first().waitFor()
  await click('Audio')
  assert.equal(await page.locator('dialog').getByLabel('Cue title').inputValue(),'Bell variation')
  await click('Close')
  const [check] = await action('/editions/inspect', () => click('Story timelines'))
  assert.equal(check.verified,true)
  await click('Editions')
  await click('Forget this witness')
  const [removed] = await action('/editions/forget', () => click('Confirm forget'))
  assert.ok(!removed.warning, removed.warning)
  assert.deepEqual(removed.editions,[])
  witness = undefined
  assert.equal((await req('/library'+address,keys[0])).status,404)
  assert.deepEqual(await (await req('/library',keys[0])).json(),[])
  await click('Close')
  if (process.argv[3]) {
    const transfer = JSON.parse((await import('node:fs')).readFileSync(process.argv[3],'utf8'))
    await click('Projects')
    await page.locator('dialog input[type=file]').setInputFiles(process.argv[3])
    await page.locator('dialog').waitFor({state:'hidden'})
    assert.equal(await beat(2).inputValue(),'[G]The city sleeps')
    await click('Production')
    await page.locator('dialog').getByRole('button',{name:/Take 1/}).first().click()
    await click('Tracks')
    await page.locator('dialog').getByText(/Original arrival/).first().waitFor()
    await page.locator('dialog').getByText('Iris · Station',{exact:true}).waitFor()
    await click('Close')
    assert.equal(await beat(2).inputValue(),'Private original')
    assert.equal(transfer.schema,'studio-project-v1')
    await click('Export')
    await page.locator('dialog select').last().selectOption({label:'Final Draft'})
    assert.doesNotMatch(await page.locator('dialog pre').innerText(),/Private original|Silent ledger/)
    await click('Close')
    console.log('Full Studio file import, take switch, location reconstruction and private export check passed')
  }
  await page.setViewportSize({width:390,height:844})
  await click('Open story navigation')
  await click('Production')
  await click('Tracks')
  assert.ok(await page.locator('dialog').evaluate(d=>d.scrollWidth<=d.clientWidth+1))
  await click('Close')
  await click('Open story navigation')
  await click('Projects')
  await page.getByRole('link',{name:'Plans and usage'}).click()
  await page.waitForURL(origin + '/billing')
  assert.deepEqual(errors,[])
  console.log('Fresh browser restored the complete edition. Retraction, mobile navigation and billing route passed.')
} catch (e) {
  if (page && !page.isClosed()) console.error((await page.locator('body').innerText()).slice(-490))
  throw e
} finally {
  try {
    if (packet) {
      const res = await req('/library',keys[0])
      if (res.ok) for(const entry of await res.json()) {
        if (entry.project !== packet.project || entry.root !== packet.expected) continue
        const removed = await req('/editions/forget?witness=' + entry.witness,keys[0],packet)
        assert.ok(removed.ok && (await removed.json()).editions.length === 0, 'Cleanup failed: '+entry.witness)
      }
    }
  } finally { await browser.close() }
}
