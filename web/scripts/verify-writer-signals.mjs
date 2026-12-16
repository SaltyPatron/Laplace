import assert from 'node:assert/strict'

export async function verifySignals({ page, open, click, close, box, cut, inspect, roundTrip }) {
  await open('The Third Strip')
  const panel = page.locator('.inspector')
  const wanted = 'Pip trusts Ren'
  const unknown = 'I can’t read the full message.'
  const question = 'What did the signs mean in The sealed parcel, beat 1?'
  const beneath = 'Sol helps Bea'
  const again = (n) => 'What did the signs mean in The parcel reopened, beat ' + n + '?'
  async function ask(name, expected, age = 15, prompt = question) {
    await click('Interview cast')
    await box.locator('select').first().selectOption({ label: name })
    assert.equal(await box.locator('.interview h2').innerText(), name + ' · age ' + age)
    await box.getByLabel('Ask a question').fill(prompt)
    await box.getByRole('button', { name: 'Ask', exact: true }).click()
    await box.locator('.inset').first().getByText(prompt, { exact: true }).waitFor()
    assert.equal(await box.locator('.inset h3').first().innerText(), expected)
    await close()
  }
  await roundTrip(await inspect(), async (story, get, proof, restore) => {
    assert.ok(!JSON.stringify(story).includes(beneath))
    assert.ok(!JSON.stringify(story).includes(wanted))
    assert.ok(!proof.some((p) => p.triple.join(' ') === wanted))
    for (const c of story.cuts) {
      const [jo, nia] = c.cast
      assert.equal(jo.born, 2000)
      assert.equal(jo.born, nia.born)
      assert.deepEqual(jo.stages, nia.stages)
      assert.equal(c.scenes[0].year, 2015)
      assert.equal(c.scenes[0].beats[0].signal.example, '')
      for (const s of c.scenes.filter((sc) => sc.beats[1]?.signal?.example))
        assert.equal(s.beats[1].signal.example, s.beats[0].id)
    }
    const line = (cut, scene, beat) =>
      proof.find((p) => p.cut === cut && p.scene === scene && p.beat === beat)
    const reading = (cut, name, scene = 1, beat = 1) =>
      line(cut, scene, beat).readings.find((r) => r.reader === name)
    const native = await get('/readings')
    assert.equal(native.status(), 200)
    const slots = await native.json()
    assert.ok(slots.length > 0, 'Native reader returned no witnessed encounters')
    const results = new Set()
    for (const p of proof.filter((r) => r.scene === 1 || r.scene === 5)) {
      for (const oracle of p.readings) {
        const rows = slots.filter((r) => r.cut === p.cut && r.account === p.id && r.reader === oracle.reader)
        assert.ok(rows.length >= 3)
        const pieces = []
        for (const [k, part] of oracle.parts.entries()) {
          const matches = rows.filter((r) => r.slot === k + 1)
          assert.ok(matches.every((r) => r.mark === part.mark && r.disputed === part.meanings > 1))
          assert.deepEqual(
            matches
              .filter((r) => r.lesson)
              .map((r) => [r.example, r.lesson])
              .sort(),
            (part.proofs ?? []).sort(),
          )
          if (part.meanings <= 1) assert.equal(matches[0].term, part.term)
          pieces.push(matches[0].term)
        }
        if (oracle.meaning) {
          assert.equal(pieces.join(' '), oracle.meaning)
          assert.match(rows[0].resolved, /^[a-f0-9]{32}$/)
          results.add(rows[0].resolved)
        } else assert.ok(rows.every((r) => r.resolved === null))
      }
    }
    assert.equal(results.size, 2)
    const response = page.waitForResponse((r) => r.url().includes('/readings/'))
    await click('Read signs from Laplace')
    const ui = await response
    assert.equal(ui.request().method(), 'GET')
    assert.deepEqual(await ui.json(), slots)
    const panelResults = box.locator('details.pathRow').filter({ hasText: 'Jo · Pip trusts Ren' })
    await panelResults.first().locator('summary').click()
    assert.ok((await panelResults.first().innerText()).includes(line('Both lessons', 3, 2).id))
    await click('Hide readings')
    console.log(
      'Native reader matched all earlier, later and alternate readings and sources',
      slots.length,
      'rows',
    )
    const jo = reading('Both lessons', 'Jo')
    assert.equal(jo.meaning, wanted)
    assert.deepEqual(
      jo.parts.map((p) => p.mark),
      ['star', 'wave', 'ring'],
    )
    assert.deepEqual(
      jo.parts.map((p) => p.term),
      ['Pip', 'trusts', 'Ren'],
    )
    const lessons = [3, 2, 3].map((scene) =>
      proof.filter((p) => p.cut === 'Both lessons' && p.scene === scene).map((p) => p.id),
    )
    assert.deepEqual(
      jo.parts.map((p) => p.proofs),
      lessons.map((ids) => [ids]),
    )
    for (const result of [
      reading('Both lessons', 'Nia'),
      reading('Missed lesson', 'Jo'),
      reading('Missed lesson', 'Nia'),
    ]) {
      assert.equal(result.meaning, null)
      assert.deepEqual(
        result.parts.map((p) => p.term),
        [null, 'trusts', null],
      )
    }
    assert.equal(line('Both lessons', 1, 1).relation, line('Both lessons', 5, 1).relation)
    assert.notEqual(line('Both lessons', 1, 1).id, line('Both lessons', 5, 1).id)
    for (const person of ['Jo', 'Nia']) {
      assert.equal(reading('Both lessons', person, 5).meaning, wanted)
      assert.equal(reading('Both lessons', person, 5, 2).meaning, beneath)
      const training = person === 'Nia' ? 4 : 3
      const sources = [1, 2].map((beat) => line('Both lessons', training, beat).id)
      assert.deepEqual(reading('Both lessons', person, 5, 2).parts[1].proofs, [sources])
    }
    assert.equal(reading('Missed lesson', 'Jo', 5).meaning, null)
    assert.equal(reading('Missed lesson', 'Nia', 5).meaning, wanted)
    await restore(async (fresh, button) => {
      await button('Evidence')
      const evidence = fresh.locator('.inspector')
      assert.match(await evidence.innerText(), /Jo · Decoded/)
      assert.match(await evidence.innerText(), /Nia · Unknown/)
      await fresh.locator('.sceneNav').nth(4).click()
      await fresh.getByLabel('Beat 2', { exact: true }).click()
      await button('Evidence')
      const nia = evidence.locator('section').filter({ hasText: 'Nia · Decoded' })
      assert.ok((await nia.innerText()).includes(beneath))
      assert.match(await nia.innerText(), /Nia returns/i)
    })
    const disputed = reading('Conflicting signs', 'Jo')
    assert.equal(disputed.meaning, null)
    assert.deepEqual(
      disputed.parts.map((p) => p.meanings),
      [2, 1, 1],
    )
    console.log(
      'PostgreSQL derived',
      jo.meaning,
      'from the witnessed pairs. Missing and disputed readings withheld.',
    )
  })
  await click('Evidence')
  const text = await panel.innerText()
  assert.match(text, /Jo · Decoded/)
  assert.match(text, /Nia · Unknown/)
  assert.match(text, /The first lesson · beat 1/i)
  assert.match(text, /The second lesson · beat 1/i)
  await click('Direction')
  await ask('Jo', wanted)
  await ask('Nia', unknown)
  await click('Export')
  for (const person of ['Jo', 'Nia']) {
    await box.getByLabel('Perspective').selectOption({ label: person + ' · handout' })
    await box.getByLabel('Stop at the selected beat').check()
    const excerpt = await box.locator('pre').innerText()
    assert.ok(excerpt.includes('star · wave · ring'))
    assert.equal(excerpt.includes(wanted), person === 'Jo')
    assert.equal(excerpt.includes('Ren helps Pip'), person === 'Jo')
  }
  await close()
  await cut('Missed lesson')
  await ask('Jo', unknown)
  await cut('Conflicting signs')
  await ask('Jo', 'I have conflicting meanings for these signs.')
  await cut('Both lessons')
  await ask('Jo', wanted)
  const select = async (scene, beat) => {
    await page
      .locator('.sceneNav')
      .nth(scene - 1)
      .click()
    await page.getByLabel('Beat ' + beat, { exact: true }).click()
  }
  await select(5, 2)
  await ask('Nia', unknown, 20)
  await ask('Nia', wanted, 20, again(1))
  await ask('Nia', beneath, 20, again(2))
  await ask('Jo', beneath, 20, again(2))
  const field = (name) =>
    panel.getByRole(['Demonstrates', 'Delivery'].includes(name) ? 'combobox' : 'textbox', {
      name,
      exact: true,
    })
  // Change just one mark in the second demonstration. Both characters,
  // the dates and the entire challenge remain identical.
  await select(3, 2)
  await field('Object sign').fill('cross')
  await select(1, 1)
  await ask('Jo', unknown)
  await select(3, 2)
  await field('Object sign').fill('star')
  await field('Demonstrates').selectOption({ index: 0 })
  await select(1, 1)
  await ask('Jo', unknown)
  await select(3, 2)
  await field('Demonstrates').selectOption({ index: 2 })
  await select(1, 1)
  await ask('Jo', wanted)
  await field('Subject sign').fill('arc')
  await ask('Jo', 'Bea trusts Ren')
  await field('Sign system').fill('Elsewhere')
  await ask('Jo', unknown)
  await field('Sign system').fill('Workshop')
  await field('Delivery').selectOption({ label: 'Sound' })
  assert.match(await page.getByTitle('Interview Jo', { exact: true }).innerText(), /Inaccessible/)
  await field('Delivery').selectOption({ label: 'Physical contact' })
  await click('Remove coded message')
  await click('Add a coded message')
  for (const [label, value] of [
    ['Sign system', 'Workshop'],
    ['Subject sign', 'star'],
    ['Relation sign', 'wave'],
    ['Object sign', 'ring'],
  ])
    await field(label).fill(value)
  await ask('Jo', wanted)
  await select(3, 1)
  await click('Edit scene')
  await box.getByLabel('Story year', { exact: true }).fill('2016')
  await box.getByRole('button', { name: /Save scene/ }).click()
  await select(1, 1)
  await ask('Jo', unknown)
  console.log(
    'Same age · lessons, missing pair, conflict, role reversal, interview, handouts, channel, system, edits and future lesson passed',
  )
}
