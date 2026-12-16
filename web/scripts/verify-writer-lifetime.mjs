import assert from 'node:assert/strict'

export async function verifyLifetime({ page, open, click, close, cut, box, inspect, roundTrip }) {
  await open('The Map Room')
  const move = 'Where did the archive move?'
  const maps = 'What does the library lend?'
  const job = 'Where do you work?'
  const none = /I don’t have an account of that/
  async function select(scene, beat, status) {
    await page
      .locator('.sceneNav')
      .nth(scene - 1)
      .click()
    await page.getByLabel('Beat ' + beat, { exact: true }).click()
    assert.match(await page.getByTitle('Interview Jo', { exact: true }).innerText(), status)
  }
  async function interview(age, pairs) {
    await click('Interview cast')
    await box.locator('select').first().selectOption({ label: 'Jo' })
    assert.equal(await box.locator('.interview h2').innerText(), 'Jo · age ' + age)
    for (const [q, expected] of pairs) {
      const input = box.getByLabel('Ask a question')
      await input.fill(q)
      await box.getByRole('button', { name: 'Ask', exact: true }).click()
      await box.locator('.inset').first().getByText(q, { exact: true }).waitFor()
      assert.match(await box.locator('.inset h3').first().innerText(), expected)
    }
    await close()
  }
  await select(2, 1, /Feels/)
  await select(2, 2, /Inaccessible/)
  await select(2, 3, /Cannot decode/)
  await interview(3, [
    [maps, none],
    [move, none],
    ['Remember what happened in scene 2, beat 3?', /could not understand/],
  ])
  await select(3, 1, /Inaccessible/)
  await select(3, 2, /Understands/)
  await interview(8, [
    [maps, /raised maps/],
    [move, none],
    [job, none],
  ])
  await click('Export')
  await box.getByLabel('Perspective').selectOption({ label: 'Jo · handout' })
  await box.getByLabel('Stop at the selected beat').check()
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
    const text = await box.locator('pre').innerText()
    assert.match(text, /raised maps/)
    assert.doesNotMatch(text, /Oak Street|waltz|first one I sent|workshop/)
  }
  await close()
  await select(4, 1, /Understands/)
  await interview(15, [
    [move, /Oak Street/],
    [job, none],
  ])
  await select(1, 1, /Communicates/)
  await interview(20, [
    [move, /Oak Street/],
    [job, /map workshop/],
  ])
  const draft = await inspect()
  await click('Story time')
  const titles = await box.locator('section.inset .row strong').allTextContents()
  assert.deepEqual(
    titles.map((t) => t.slice(0, 4)),
    ['2003', '2008', '2015', '2020'],
  )
  await roundTrip(draft, async (story, get, proof) => {
    assert.deepEqual(
      story.cuts[0].scenes.map((s) => s.year),
      [2020, 2003, 2008, 2015],
    )
    assert.deepEqual(
      story.cuts[0].cast.find((p) => p.name === 'Jo').stages.map((s) => s.age),
      [0, 8, 15, 20],
    )
    const trace = await get('/perceptions')
    assert.equal(trace.status(), 200)
    const rows = await trace.json()
    const forJo = (name) => rows.filter((x) => x.reader === 'Jo' && x.cut === name)
    const jo = forJo('The letter')
    assert.deepEqual(
      jo.map((r) => [r.age, r.reception]),
      [
        [3, 'Feels'],
        [3, 'Inaccessible'],
        [3, 'Cannot decode'],
        [8, 'Inaccessible'],
        [8, 'Understands'],
        [15, 'Understands'],
        [20, 'Communicates'],
        [20, 'Communicates'],
      ],
    )
    assert.equal(new Set(jo.map((x) => x.lifeStage)).size, 4)
    assert.ok(jo.every((r) => r.lifeStage && r.occurrence && r.person))
    for (const i of [1, 2, 3]) assert.deepEqual([jo[i].words, jo[i].mode, jo[i].relation], [null, null, null])
    assert.match(jo[4].words, /raised maps/)
    assert.match(jo[5].words, /Oak Street/)
    assert.equal(jo[5].relation, jo[7].relation)
    assert.equal(jo[7].mode, 'Retells')
    const alternate = forJo('Print notice only')
    assert.equal(alternate[5].reception, 'Inaccessible')
    assert.equal(alternate[5].words, null)
    assert.equal(alternate[7].relation, null)
    const request = page.waitForResponse((r) => r.url().includes('/perceptions/'))
    await click('Trace experience in Laplace')
    const ui = await request
    assert.equal(ui.request().method(), 'GET')
    assert.deepEqual(await ui.json(), rows)
    await box.getByLabel('Recorded performer').selectOption({ label: 'Jo' })
    const noticeDetails = box.locator('details.pathRow').filter({ hasText: 'Braille · Understands' })
    await noticeDetails.locator('summary').click()
    assert.ok((await noticeDetails.innerText()).includes(jo[5].occurrence))
    await box.getByLabel('Recorded cut').selectOption({ label: 'Print notice only' })
    await box.getByText('Print · Inaccessible', { exact: true }).waitFor()
    assert.equal(await noticeDetails.count(), 0)
    await click('Hide experience')
    console.log(
      'Native access from stored profiles, language, sensory channels and ages across both cuts passed',
    )
    const conversations = await (await get('/conversations')).json()
    const line = (cut) =>
      conversations
        .filter((c) => c.cut === cut)
        .flatMap((c) => c.lines)
        .find((l) => l.text.includes('find the archive'))
    const original = proof.filter((p) => p.cut === 'The letter')
    const letter = original.find((p) => p.mode === 'Retells')
    const notice = original.find((p) => p.year === '2015')
    assert.equal(notice.delivery, 'Braille')
    assert.equal(letter.delivery, 'Print')
    assert.equal(letter.year, '2020')
    assert.equal(jo[5].occurrence, notice.id)
    assert.equal(jo[7].occurrence, letter.id)
    assert.equal(letter.source, notice.id)
    assert.equal(line('The letter').source, notice.id)
    const alt = proof.filter((p) => p.cut === 'Print notice only')
    assert.equal(alt.find((p) => p.year === '2015').delivery, 'Print')
    assert.ok(!alt.some((p) => p.mode === 'Retells'))
    assert.equal(line('Print notice only').account, null)
    assert.equal(line('Print notice only').source, null)
  })
  await cut('Print notice only')
  await select(4, 1, /Inaccessible/)
  await interview(15, [[move, none]])
  await select(1, 2, /Communicates/)
  await interview(20, [
    [move, none],
    [job, /map workshop/],
  ])
  await select(4, 1, /Inaccessible/)
  await page.getByRole('combobox', { name: 'Delivery', exact: true }).selectOption({ label: 'Braille' })
  await interview(15, [[move, /Oak Street/]])
  await click('Edit scene')
  await box.getByLabel('Story year', { exact: true }).fill('2021')
  await box.getByRole('button', { name: /Save scene/ }).click()
  await select(1, 1, /Communicates/)
  await interview(20, [[move, none]])
  await page.locator('button.actor').first().click()
  assert.equal(await box.getByLabel('Birth year').inputValue(), '2000')
  await box.getByLabel('From age', { exact: true }).nth(1).fill('16')
  await click('Save performer')
  await page.locator('.sceneNav').nth(3).click()
  await click('Edit scene')
  await box.getByLabel('Story year', { exact: true }).fill('2015')
  await box.getByRole('button', { name: /Save scene/ }).click()
  await select(4, 1, /Cannot decode/)
  await interview(15, [[move, none]])
  console.log(
    'Ages 3, 8, 15, 20 · access, understanding, communication, background, flashbacks, 7 handouts, time and skill edits passed',
  )
}
