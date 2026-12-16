import { production, session } from './production'
import { active, actor, beat, blank, cloneCut, fact, scene, uid } from './story'
import type { Actor, Beat, Fact } from './story'

const entry = (subject: string, predicate: string, target: string, o: Partial<Fact> = {}): Fact => ({
  ...fact(),
  subject,
  predicate,
  target,
  ...o,
})
const line = (a: Actor, text: string, o: Partial<Beat> = {}) =>
  beat(text, { actor: a.id, kind: 'Dialogue', mode: 'Says', language: 'Common', ...o })
export function borrowed() {
  const story = blank(
    'The Borrowed Name',
    'Campaign',
    'A changeling walks into a walled city wearing the face of an elf. A routine greeting puts the disguise to the test.',
  )
  const c = active(story)
  c.name = 'The bluff'
  const nix = {
    ...actor('Nix', 0),
    role: 'Changeling · Warlock',
    bio: 'A solitary contract assassin travelling under an elven guise. Nix speaks Common and keeps the name Marcos Feradar for formal occasions.',
    voice: 'Quiet, dry. A pause before every admission.',
  }
  const sael = {
    ...actor('Sael', 1),
    role: 'Elf · Gate clerk',
    bio: 'Every traveller leaves a name. Sael keeps two ledgers and never raises her voice.',
    languages: ['Common', 'Elvish'],
    voice: 'Precise, measured, almost polite.',
  }
  const ivo = {
    ...actor('Ivo', 2),
    role: 'Human · Courier',
    bio: 'A collector of stories who will trade two of them for a hot meal.',
    voice: 'Fast and conspiratorial.',
  }
  c.cast = [nix, sael, ivo]
  const mask = entry('Nix', 'assumes the form of', 'Marcos Feradar', {
    truth: 'True',
    known: [nix.id],
    category: 'Magic',
    source: 'Character sheet',
  })
  const skill = entry('Nix', 'speaks', 'Elvish', {
    truth: 'False',
    known: [nix.id],
    category: 'Condition',
    source: 'Character sheet',
    question: 'Do you speak Elvish?',
    answer: 'No. The ears came with the face. The language didn’t.',
  })
  const account = entry('Marcos Feradar', 'grew up with', 'humans', {
    category: 'Backstory',
    source: 'Unverified cover story',
    question: 'Who raised Marcos Feradar?',
  })
  const rule = entry('The west gate', 'requires', 'a blue seal after dusk', {
    truth: 'True',
    category: 'Rule',
    known: [sael.id],
    source: 'City charter, article 7',
    question: 'What do I need at the gate?',
    answer: 'After dusk? A blue seal. Even the mayor has to show one.',
  })
  const seal = entry('Ivo', 'carries', 'a blue seal', {
    truth: 'True',
    category: 'Item',
    known: [ivo.id],
    source: 'Courier inventory',
    question: 'What’s in your pocket?',
    answer: 'A little blue wax. Enough to get us both through the gate.',
  })
  const treaty = entry('The river treaty', 'closed', 'the east gate', {
    truth: 'True',
    category: 'History',
    known: [sael.id, ivo.id],
    source: 'City archive',
  })
  c.facts = [mask, skill, account, rule, seal, treaty]
  const bluff = line(
    nix,
    "This is embarassing but... I grew up with humans, so... i don't actually speak my native tongue",
    { fact: account.id, cue: 'PersonX tells a lie', seconds: 7 },
  )
  const first = scene('The west gate', [nix.id, sael.id])
  first.slug = 'EXT. CITY GATE — DUSK'
  first.beats = [
    beat('Marcos Feradar', { kind: 'Disguise', actor: nix.id, listeners: [], fact: mask.id, seconds: 2 }),
    beat('A lantern sways above the arch. The clerk looks up, sees an elf and closes the common ledger.'),
    line(sael, 'Sáren vel. Ithal en var?', {
      language: 'Elvish',
      subtitle: 'Welcome home. Where is your blue seal?',
      fact: rule.id,
      cue: 'PersonX asks a question',
      seconds: 4,
    }),
    bluff,
    line(sael, 'Then we shall do this in Common. Your name?'),
    line(nix, 'Marcos Feradar. Two r’s in the family name.'),
  ]
  const hall = scene('The second ledger', [sael.id, ivo.id])
  hall.slug = 'INT. RECORDS HALL — NIGHT'
  hall.beats = [
    beat('Someone has scratched a name out of the blue ledger.'),
    line(ivo, 'Who was the elf?'),
    line(sael, 'Marcos Feradar. He says he grew up with humans.', {
      fact: account.id,
      mode: 'Retells',
      from: bluff.id,
      requires: account.id,
    }),
    line(ivo, 'So did I. Funny how I remember every other child in the village.'),
  ]
  const river = scene('A seal of blue wax', [nix.id, ivo.id])
  river.slug = 'EXT. RIVER STEPS — NIGHT'
  river.beats = [
    beat('Across the river the last bell sounds.', { kind: 'Sound' }),
    beat('Ivo turns out a pocket. A disk of blue wax rolls down the steps.', {
      actor: ivo.id,
      fact: seal.id,
    }),
    line(ivo, 'I think this is what she wanted.'),
    line(nix, 'I think you want me to ask what it costs.', { requires: seal.id }),
  ]
  c.scenes = [first, hall, river]
  const other = cloneCut(c, 'Ask for a translation')
  other.scenes[0].beats.splice(
    3,
    3,
    line(nix, 'In Common, please.'),
    line(sael, 'After dusk you need a blue seal.', { fact: rule.id }),
    line(nix, 'Where do I get one?', { requires: rule.id }),
  )
  other.scenes[1].beats.splice(2, 2, line(sael, 'I never got a name. He asked about the seal.'))
  story.cuts.push(other)
  return story
}
export function signal() {
  const story = blank(
    'Last Transmission',
    'Screenplay',
    'The last words from a lighthouse mean different things on opposite sides of the glass.',
  )
  const c = active(story)
  const maria = { ...actor('Maria', 0), languages: ['Italian', 'English'], role: 'Keeper' }
  const sofia = { ...actor('Sofia', 1), languages: ['Italian'], role: 'Radio operator' }
  const david = { ...actor('David', 2), languages: ['English'], role: 'Visitor' }
  c.cast = [maria, sofia, david]
  const dog = entry('The dog', 'returned to', 'the lighthouse', { category: 'Event' })
  c.facts = [dog]
  const s = scene(
    'The signal',
    c.cast.map((a) => a.id),
  )
  s.slug = 'INT. LANTERN ROOM — DAWN'
  const said = line(maria, 'Il cane è tornato.', {
    language: 'Italian',
    subtitle: 'The dog is back.',
    fact: dog.id,
  })
  s.beats = [
    beat('Three knocks against the glass.', { kind: 'Sound' }),
    said,
    line(sofia, 'Da solo?', { language: 'Italian', subtitle: 'Alone?' }),
    line(david, 'What did she say?', { language: 'English', cue: 'PersonX asks a question' }),
    line(maria, 'The dog is back.', { language: 'English', fact: dog.id, mode: 'Retells', from: said.id }),
  ]
  c.scenes = [s]
  return story
}
export function archive() {
  const story = blank(
    'The Flood Register',
    'History',
    'A fictional oral history. A reported evacuation time conflicts with a contemporary diary.',
  )
  const c = active(story)
  const a = { ...actor('Ari', 0), role: 'Archivist' },
    b = { ...actor('Kit', 1), role: 'Ferry clerk' },
    d = { ...actor('Elin', 2), role: 'Passenger' }
  c.cast = [a, b, d]
  const f = entry('The last ferry', 'departed before', 'midnight', {
    category: 'History',
    source: 'Oral history 04 and diary page 18',
  })
  c.facts = [f]
  const s = scene('The river crossing', [a.id, b.id])
  const t = scene('The passenger diary', [a.id, d.id])
  const l = line(b, 'We cast off before midnight. I remember the clock.', { fact: f.id })
  s.beats = [line(a, 'When did the last ferry leave?', { cue: 'PersonX asks a question' }), l]
  t.beats = [
    line(a, 'The clerk puts it before twelve.', { fact: f.id, mode: 'Retells', from: l.id }),
    line(d, 'No. I heard twelve strikes while we were tied up.', { fact: f.id, mode: 'Denies' }),
  ]
  c.scenes = [s, t]
  return story
}

export function air() {
  const story = blank(
    'Nine Minutes Late',
    'Audio drama',
    'The station clock stops at nine. A producer has four minutes to decide whether two callers are confirming each other or repeating the same rumor.',
  )
  const c = active(story)
  c.name = 'The broadcast'
  const lucia = { ...actor('Lucia', 0), role: 'Conductor', languages: ['Italian'] }
  const tess = { ...actor('Tess', 1), role: 'Producer', languages: ['Italian', 'English'] }
  const ben = { ...actor('Ben', 2), role: 'Host', languages: ['English'] }
  const rue = { ...actor('Rue', 3), role: 'Caller', languages: ['English'] }
  c.cast = [lucia, tess, ben, rue]
  const claim = entry('The night train', 'left at', 'nine', {
    category: 'Event',
    source: 'Platform recording and live calls',
  })
  c.facts = [claim]
  const first = scene('Platform tape', [lucia.id, tess.id, ben.id])
  const original = line(lucia, 'Il treno è partito alle nove.', {
    language: 'Italian',
    subtitle: 'The train left at nine.',
    fact: claim.id,
  })
  first.beats = [
    beat('A whistle. A clock ticks once, then stops.', { kind: 'Sound' }),
    original,
    line(ben, 'What did she say?', { language: 'English' }),
  ]
  const studio = scene('Talkback', [tess.id, ben.id, rue.id])
  const relay = line(tess, 'She says it left at nine.', {
    language: 'English',
    mode: 'Retells',
    from: original.id,
    fact: claim.id,
    listeners: [ben.id],
  })
  studio.beats = [
    beat('Keep the witness address off the air. Room 306.', { kind: 'Note' }),
    relay,
    line(ben, 'Keep the caller on the line.', { language: 'English' }),
  ]
  const onAir = scene('On air', [ben.id, rue.id, tess.id])
  const headline = line(ben, 'The conductor puts departure at nine.', {
    language: 'English',
    fact: claim.id,
    mode: 'Retells',
    from: relay.id,
    requires: claim.id,
  })
  onAir.beats = [
    headline,
    line(rue, 'No. At nine I was still on the platform, looking through its windows.', {
      language: 'English',
      fact: claim.id,
      mode: 'Denies',
    }),
    line(ben, 'How can you be sure?', { language: 'English' }),
    line(rue, 'Because at nine past, my daughter waved goodbye.', { language: 'English' }),
  ]
  c.scenes = [first, studio, onAir]
  const muted = cloneCut(c, 'Talkback muted')
  muted.scenes[1].beats[1].listeners = []
  const correction = cloneCut(c, 'The correction')
  correction.scenes[2].beats.push(
    line(tess, 'Our caller disputes the departure time.', {
      language: 'English',
      newConversation: true,
      fact: claim.id,
      mode: 'Retells',
      from: onAir.beats[1].id,
    }),
  )
  story.cuts.push(muted, correction)
  return story
}

export function encore() {
  const story = blank(
    'After the Encore',
    'Music',
    'An absent soloist leaves a cue for her understudy. A prop must change hands before the reprise.',
  )
  const c = active(story)
  c.name = 'Opening night'
  const noa = { ...actor('Noa', 0), role: 'Soloist', languages: ['Spanish', 'English'] }
  const hazel = { ...actor('Hazel', 1), role: 'Understudy', languages: ['English'] }
  const kit = { ...actor('Kit', 2), role: 'Stage manager', languages: ['Spanish', 'English'] }
  c.cast = [noa, hazel, kit]
  const lyric = entry('The last verse', 'starts on', 'the third bell', {
    category: 'Rule',
    source: 'Conductor’s score',
  })
  c.facts = [lyric]
  const wings = scene(
    'In the wings',
    c.cast.map((a) => a.id),
  )
  const cue = line(noa, 'A la tercera campana.', {
    kind: 'Lyric',
    language: 'Spanish',
    subtitle: 'At the third bell.',
    fact: lyric.id,
  })
  wings.beats = [
    beat('Noa takes a brass key from the piano.'),
    cue,
    beat('I hope she remembers the ending.', { kind: 'Thought', actor: noa.id }),
    line(kit, 'Wait for the third bell.', {
      language: 'English',
      fact: lyric.id,
      mode: 'Retells',
      from: cue.id,
      listeners: [hazel.id],
    }),
  ]
  const reprise = scene('Reprise', [hazel.id, kit.id])
  reprise.beats = [
    beat('Three bells. The curtain lifts.', { kind: 'Sound' }),
    line(hazel, '[Am]Turn the key, [F]wake the city.', {
      kind: 'Lyric',
      language: 'English',
      requires: lyric.id,
    }),
    beat('Hazel leaves the brass key under the piano.'),
  ]
  c.scenes = [wings, reprise]
  const p = production()
  c.production = p
  const key = uid()
  p.entities.push({
    id: key,
    kind: 'Element',
    name: 'Brass key',
    roleLabel: 'Hero prop',
    summary: 'Opens the music box.',
    voiceProfile: '',
    colorHex: '#e7b66a',
  })
  p.audioCues.push({
    id: uid(),
    kind: 'Song',
    title: 'Wake the City',
    sceneSessionId: reprise.id,
    linkedEntityId: hazel.id,
    startTick: 2,
    endTick: 4,
    keySignature: 'A minor',
    timeSignature: '6/8',
    tempoBpm: 84,
    instrumentation: 'Piano and bells',
    mood: 'Hushed',
    chordProgression: 'Am F',
    lyricsOrCueNotes: 'Hold the final chord until blackout.',
    isDiegetic: true,
    colorHex: '#81c8c2',
  })
  wings.session = session(0)
  reprise.session = { ...session(1), startTick: 2, endTick: 4 }
  const take = wings.session.takes[0]
  take.name = 'The handoff'
  const change = {
    sceneSessionId: wings.id,
    sceneTakeId: take.id,
    deltaKind: 'AcquiredElement',
    targetEntityId: key,
    payload: 'Brass key',
  }
  const acquire = {
    ...change,
    id: uid(),
    sessionTurnId: wings.beats[0].id,
    subjectEntityId: noa.id,
    orderIndex: 1,
  }
  const handoff = beat('Noa presses the key into Hazel’s palm.')
  wings.beats.push(handoff)
  wings.session.deltas = [
    acquire,
    { ...change, id: uid(), sessionTurnId: handoff.id, subjectEntityId: hazel.id, orderIndex: 2 },
  ]
  reprise.session.deltas = [
    {
      ...change,
      id: uid(),
      subjectEntityId: hazel.id,
      deltaKind: 'LostElement',
      orderIndex: 1,
      sceneSessionId: reprise.id,
      sceneTakeId: reprise.session.activeTakeId!,
      sessionTurnId: reprise.beats[2].id,
    },
  ]
  const alternate = cloneCut(c, 'Missing handoff')
  alternate.scenes[0].beats.pop()
  alternate.scenes[0].session!.deltas.pop()
  story.cuts.push(alternate)
  return story
}
