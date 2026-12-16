import { active, actor, beat, blank, cloneCut, fact, scene, type Actor, type Cut } from './story'
import { defaultStage } from './perspective'
import type { Signal } from './signals'

// Only demonstrations have an authored translation. The strip
// in the opening scene contains a new combination, with roles reversed.
export function strips() {
  const s = blank(
    'The Third Strip',
    'Novel',
    'Two apprentices receive the same raised signs. Follow their earlier lessons in Story time, then compare their readings in Evidence.',
  )
  const c = active(s)
  c.name = 'Both lessons'
  const learner = (name: string, i: number): Actor => ({
    ...actor(name, i),
    born: 2000,
    role: 'Apprentice',
    languages: ['English'],
    stages: [
      { age: 0, languages: ['English'], senses: ['Touch'], read: ['Fingerspelling in hand'], express: [] },
    ],
  })
  const jo = learner('Jo', 0),
    nia = learner('Nia', 1)
  const teacher: Actor = {
    ...actor('Eda', 2),
    role: 'Instructor',
    born: 1970,
    languages: ['English'],
    stages: [{ ...defaultStage(['English']), express: ['Fingerspelling in hand'] }],
  }
  c.cast = [jo, nia, teacher]
  const pair = (
    cut: Cut,
    title: string,
    year: number,
    words: Signal['marks'],
    marks: Signal['marks'],
    witnesses: string[],
  ) => {
    const sc = { ...scene(title, [jo.id, nia.id, teacher.id]), year }
    const [subject, predicate, target] = words
    const f = { ...fact(), subject, predicate, target, source: 'Eda’s demonstration' }
    cut.facts.push(f)
    const message = beat(words.join(' ') + '.', {
      actor: teacher.id,
      kind: 'Dialogue',
      mode: 'Says',
      language: 'English',
      route: 'Fingerspelling in hand',
      listeners: witnesses,
      fact: f.id,
    })
    sc.beats = [
      message,
      beat('Eda guides their hands along a strip of raised signs.', {
        route: 'Physical contact',
        listeners: [jo.id, nia.id],
        signal: { system: 'Workshop', marks, example: message.id },
      }),
    ]
    return sc
  }
  const first = pair(
    c,
    'The first lesson',
    2008,
    ['Bea', 'trusts', 'Sol'],
    ['arc', 'wave', 'bar'],
    [jo.id, nia.id],
  )
  const second = pair(c, 'The second lesson', 2011, ['Ren', 'helps', 'Pip'], ['ring', 'dot', 'star'], [jo.id])
  const test = { ...scene('The sealed parcel', [jo.id, nia.id]), year: 2015 }
  test.beats = [
    beat('Inside the parcel is a third strip. Both apprentices trace its three raised shapes.', {
      route: 'Physical contact',
      signal: { system: 'Workshop', marks: ['star', 'wave', 'ring'], example: '' },
    }),
  ]
  const later = pair(c, 'Nia returns', 2017, ['Pip', 'helps', 'Ren'], ['star', 'dot', 'ring'], [nia.id])
  later.cast = [teacher.id, nia.id]
  later.beats[1].listeners = [nia.id]
  later.beats[1].text = 'Eda slides the practice board under Nia’s fingertips.'
  const revisit = { ...scene('The parcel reopened', [jo.id, nia.id]), year: 2020 }
  revisit.beats = [
    beat('Five years later, they run their fingers over the same strip again.', {
      route: 'Physical contact',
      signal: structuredClone(test.beats[0].signal!),
    }),
    beat('There is another message embossed on the underside of the lid.', {
      route: 'Physical contact',
      signal: { system: 'Workshop', marks: ['bar', 'dot', 'arc'], example: '' },
    }),
  ]
  c.scenes = [test, first, second, later, revisit]
  const missed = cloneCut(c, 'Missed lesson')
  missed.scenes[2].beats[0].listeners = []
  const disputed = cloneCut(c, 'Conflicting signs')
  disputed.scenes.push(
    pair(disputed, 'A different reading', 2012, ['Bea', 'helps', 'Sol'], ['star', 'dot', 'bar'], [jo.id]),
  )
  s.cuts.push(missed, disputed)
  return s
}
