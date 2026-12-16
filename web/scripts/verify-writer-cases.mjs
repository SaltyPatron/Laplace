import assert from 'node:assert/strict'

const on = (lines, subject) => lines.filter((l) => l.triple[0] === subject)
const modes = (lines) => lines.map((l) => l.mode)
const order = (lines, expected) => {
  assert.deepEqual(modes(lines), expected)
  assert.equal(new Set(lines.map((l) => l.relation)).size, 1)
  for (const [i, l] of lines.entries()) {
    assert.equal(l.source, l.mode === 'Retells' ? lines[i - 1].id : null)
    assert.ok(l.text)
  }
}
async function dialogue(get, lines) {
  const response = await get('/conversations')
  assert.equal(response.status(), 200)
  const conversations = await response.json()
  const rows = conversations.flatMap((c) => c.lines.map((l) => ({ ...l, cut: c.cut })))
  for (const row of rows.filter((l) => l.account)) {
    const event = lines.find((l) => l.cut === row.cut && l.id === row.id)
    assert.ok(event && row.context)
    assert.equal(row.text, event.text)
    assert.equal(row.account, event.mode)
    assert.equal(row.source, event.source)
  }
  return rows
}
export async function verifyCase(s, get, lines) {
  const c = s.cuts[0]
  switch (s.title) {
    case 'The Amber Scarf': {
      assert.equal(lines.length, 5)
      const contested = on(lines, 'The robber').filter((l) => l.triple[1] === 'was')
      order(contested, ['Says', 'Retells', 'Retells', 'Denies'])
      assert.equal(contested[0].triple[2], 'Ellis')
      assert.ok(lines.every((l) => l.citation === 'Invented'))
      const rows = await dialogue(get, lines)
      assert.deepEqual(
        contested.map((l) => rows.find((r) => r.id === l.id)?.speaker),
        ['Porter', 'Reporter', 'Host', 'Clerk'],
      )
      assert.equal(c.facts.find((f) => f.target === 'Ellis').truth, 'Open')
      console.log('Robbery · one identification relayed twice, independent denial, identity open')
      break
    }
    case 'The Clock in Flat Six': {
      assert.equal(lines.length, 5)
      order(on(lines, 'The watch'), ['Says', 'Denies'])
      assert.deepEqual(
        on(lines, 'Envelope 6').map((l) => l.triple.slice(1)),
        [
          ['was left by', 'Luc'],
          ['was opened by', 'Lee'],
        ],
      )
      assert.equal(on(lines, 'Lobby clock')[0].scene, 3)
      assert.equal(on(lines, 'Lobby clock')[0].triple[2], 'nine minutes')
      assert.equal(c.facts.find((f) => f.target === 'whom?').truth, 'Open')
      assert.equal((await dialogue(get, lines)).length, 2)
      console.log('Burglary · conflicting times, next-day clock observation and two custody endpoints only')
      break
    }
    case 'The Blue Carbuncle': {
      assert.equal(lines.length, 5)
      assert.ok(lines.every((l) => l.citation === 'Published fiction'))
      const jewel = lines.filter((l) => l.triple[2] === 'Blue carbuncle')
      assert.deepEqual(
        jewel.map((l) => [l.scene, ...l.triple.slice(0, 2)]),
        [
          [1, 'John Horner', 'is accused of taking'],
          [2, 'James Ryder', 'admits taking'],
        ],
      )
      assert.equal(on(lines, 'Holmes')[0].triple[1], 'predicts')
      assert.ok(!c.scenes[1].cast.includes(c.cast.find((a) => a.name === 'Newspaper reader').id))
      assert.equal(c.facts.filter((f) => f.citation.excerpt).length, 4)
      console.log('Doyle · charge, private admission and prediction stayed distinct')
      break
    }
    case 'The Flood Register': {
      order(lines, ['Says', 'Retells', 'Denies'])
      const rows = (await dialogue(get, lines)).filter((l) => l.account)
      assert.deepEqual(
        rows.map((l) => l.speaker),
        ['Kit', 'Ari', 'Elin'],
      )
      assert.equal(c.facts[0].truth, 'Open')
      console.log('History · ferry clerk → archivist, passenger denial, departure time open')
      break
    }
    case 'Last Transmission': {
      order(lines, ['Says', 'Retells'])
      const rows = await dialogue(get, lines)
      assert.deepEqual(
        rows.map((l) => l.speaker),
        ['Maria', 'Sofia', 'David', 'Maria'],
      )
      assert.equal(rows[0].language, 'ita')
      assert.equal(rows[3].language, 'eng')
      assert.equal(rows[3].source, rows[0].id)
      assert.equal(rows[2].account, null)
      console.log('Lighthouse · Italian original → English retelling, David’s question carries no claim')
      break
    }
    case 'After the Encore': {
      assert.deepEqual(
        s.cuts.map((k) => k.name),
        ['Opening night', 'Missing handoff'],
      )
      const dialogueLines = await dialogue(get, lines)
      for (const [i, k] of s.cuts.entries()) {
        const moments = lines.filter((l) => l.cut === k.name)
        order(moments, ['Says', 'Retells'])
        assert.equal(moments[0].text, 'A la tercera campana.')
        assert.equal(dialogueLines.find((l) => l.cut === k.name && l.speaker === 'Kit').source, moments[0].id)
        const deltas = k.scenes.flatMap((sc) => sc.session.deltas)
        const who = (d) => k.cast.find((a) => a.id === d.subjectEntityId)?.name
        assert.deepEqual(deltas.map(who), i ? ['Noa', 'Hazel'] : ['Noa', 'Hazel', 'Hazel'])
        assert.equal(deltas.at(-1).deltaKind, 'LostElement')
        assert.ok(
          deltas.every(
            (d) => d.targetEntityId === k.production.entities.find((e) => e.name === 'Brass key').id,
          ),
        )
        assert.equal(k.production.audioCues[0].tempoBpm, 84)
      }
      console.log('Music · lyric source, 84 BPM cue and different handoff histories recovered in both cuts')
      break
    }
    case 'The Borrowed Name': {
      const rows = await dialogue(get, lines)
      const bluff = rows.find((r) => r.text.includes('I grew up with humans'))
      assert.equal(bluff.speaker, 'Marcos Feradar')
      assert.equal(rows.find((r) => r.account === 'Retells').source, bluff.id)
      assert.ok(!rows.some((r) => r.cut === 'Ask for a translation' && r.account === 'Retells'))
      assert.equal(c.facts.find((f) => f.subject === 'Nix' && f.target === 'Elvish').truth, 'False')
      const rolls = c.scenes.flatMap((sc) => sc.beats).filter((b) => b.check)
      assert.equal(rolls.length, 2)
      assert.deepEqual(
        rolls.map((b) => b.text),
        ['Kept a foothold.', 'Lost a foothold.'],
      )
      for (const b of rolls) {
        const x = b.check
        assert.ok(x.die >= 1 && x.die <= 20)
        const success = x.die + x.modifier >= x.difficulty
        assert.equal(b.text, success ? x.success : x.failure)
        assert.equal(lines.find((l) => l.text === b.text).triple[1], success ? 'passed' : 'failed')
        assert.ok(!b.listeners.includes(c.cast.find((a) => a.name === 'Sael').id))
      }
      assert.ok(!s.cuts[1].scenes.some((sc) => sc.beats.some((b) => b.check)))
      console.log('Nix · guise, language, alternate branch and both private d20 results recovered')
      break
    }
    default:
      throw Error('Missing expected scenario: ' + s.title)
  }
}
