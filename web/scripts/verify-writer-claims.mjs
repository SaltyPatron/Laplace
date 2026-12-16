import assert from 'node:assert/strict'

export async function verifyClaims({ page, open, click, close, box, inspect, roundTrip, readDatabase }) {
  const text = 'Iris carries the blue ledger. Denis writes a book. Nobody carries the ledger.'
  await click('Projects')
  await box.getByLabel('Title', { exact: true }).fill('Ledger readings')
  await click('Create project')
  const first = page.getByLabel('Beat 1', { exact: true })
  await first.fill(text)
  const inspectText = async (scope) => {
    await click('Find claims')
    await box.getByRole('button', { name: scope, exact: true }).click()
    await click('Analyze text')
    await box.getByText(/Reviewed .* eligible beats?/).waitFor({ timeout: 40000 })
  }
  await inspectText('Beat')
  assert.equal(await box.locator('button.pick').count(), 2)
  assert.match(await box.innerText(), /Interrogative or negative/)
  await box.getByRole('button', { name: /Iris → carries → the blue ledger/ }).click()
  await box.getByRole('button', { name: /Denis → writes → a book/ }).click()
  await click('Link selected claims · 2')
  assert.equal(
    await page.locator('textarea').evaluateAll((xs) =>
      xs
        .filter((x) => /^Beat [123]$/.test(x.ariaLabel))
        .map((x) => x.value)
        .join(''),
    ),
    text,
  )
  const draft = await inspect()
  await roundTrip(draft, async (story, get, proof, restore) => {
    const [c] = story.cuts
    const beats = c.scenes[0].beats
    assert.equal(beats.map((b) => b.text).join(''), text)
    assert.equal(
      beats.reduce((sum, b) => sum + b.seconds, 0),
      4,
    )
    assert.equal(beats[2].fact, '')
    assert.deepEqual(
      c.facts.map((x) => x.truth),
      ['Open', 'Open'],
    )
    assert.deepEqual(
      proof.map((x) => x.triple),
      [
        ['Iris', 'carries', 'the blue ledger'],
        ['Denis', 'writes', 'a book'],
      ],
    )
    for (const [i, p] of proof.entries()) {
      const g = beats[i].grammar
      assert.equal(p.relation, g.relation)
      const check = readDatabase('./writer-grammar.sql', {
        source: g.witness,
        context: g.context,
        relation: g.relation,
        arcs: '{' + g.evidence.slice(-2).join(',') + '}',
        evidence: '{' + g.evidence.join(',') + '}',
      })
      const root = i === 0 ? 'carries' : 'write'
      assert.deepEqual(check, {
        heads: [
          ['nsubj', root],
          ['obj', root],
        ],
        direct: 0,
        missing: 0,
        unsupported: 0,
      })
    }
    await restore(async (fresh, button) => {
      await button('Evidence')
      const inspector = fresh.locator('.inspector')
      await inspector.getByText(/Grammar evidence/).click()
      assert.ok((await inspector.innerText()).includes(beats[0].grammar.context))
    })
  })
  await first.fill('Iris carries a letter.')
  const [, changed] = await inspect()
  assert.equal(changed.accounts.length, 1)
  await close()
  await page
    .getByLabel('Beat 3', { exact: true })
    .fill(
      'Pip carries the letter. Iris carries the letter? Iris does not carry the book. Iris and Pip carry the book.',
    )
  await inspectText('Cut')
  assert.equal(await box.locator('button.pick').count(), 1)
  assert.match(await box.innerText(), /Pip → carries → the letter/)
  await close()
  await open('The Borrowed Name')
  const line = page.getByLabel('Beat 2', { exact: true })
  await line.fill('Nix carries the letter. Marcos Feradar opens the door. Nix does not carry the letter.')
  await line.click()
  await inspectText('Beat')
  const candidates = box.locator('button.pick')
  assert.equal(await candidates.count(), 2)
  assert.match(await candidates.nth(0).innerText(), /Nix → carries → the letter/)
  assert.match(await candidates.nth(1).innerText(), /Marcos Feradar → opens → the door/)
  await candidates.nth(0).click()
  await candidates.nth(1).click()
  await click('Link selected claims · 2')
  await roundTrip(await inspect(), async (story, get, proof) => {
    const cut = story.cuts[0]
    const statements = cut.scenes[0].beats.slice(1, 4)
    assert.deepEqual(
      statements.map((b) => b.grammar?.declaredNames),
      [['Nix'], ['Marcos Feradar'], undefined],
    )
    for (const b of statements.slice(0, 2)) {
      const found = proof.find((x) => x.cut === cut.name && x.relation === b.grammar.relation)
      assert.ok(found && found.triple[0] === b.grammar.declaredNames[0])
      assert.ok(!proof.some((x) => x.cut !== cut.name && x.relation === found.relation))
    }
    assert.ok(!proof.some((x) => x.text?.startsWith('Nix does not carry')))
  })
  const extra = page.getByLabel('Beat 4', { exact: true })
  await extra.fill('Nix sees Sael. Sael speaks Elvish. Nix does not speak Elvish. Nixie speaks Elvish.')
  await extra.click()
  await inspectText('Beat')
  assert.equal(await candidates.count(), 2)
  assert.match(await candidates.nth(0).innerText(), /Nix → sees → Sael/)
  assert.match(await candidates.nth(1).innerText(), /Sael → speaks → Elvish/)
  await box
    .getByText(/Grammar evidence/)
    .nth(1)
    .click()
  assert.match(await box.innerText(), /Names supplied by the manuscript · Sael · Elvish/)
  await close()
  console.log('Manuscript-specific names, roles, language, negation and partial-name control passed')
  console.log('Cast and earlier disguise supplied by the cut, negative withheld, other cut unchanged')
  console.log(
    'Prose to reviewed claims, shared grammar source, separate authorship, review after edits, negative, question, compound and changed participant passed',
  )
}
