import { active, actor, beat, blank, fact, scene, type Fact } from './story'
import { cooper } from './cooper'

const text =
  'https://en.wikisource.org/wiki/The_Adventures_of_Sherlock_Holmes_(1892,_US)/The_Adventure_of_the_Blue_Carbuncle'
const book = 'Arthur Conan Doyle · The Adventure of the Blue Carbuncle (1892 US edition)'
const record = (
  subject: string,
  predicate: string,
  target: string,
  source: string,
  locator: string,
  excerpt = '',
): Fact => ({
  ...fact(),
  subject,
  predicate,
  target,
  source,
  citation: {
    url: source === book ? text : '',
    locator,
    excerpt,
    kind: source === book ? 'Published fiction' : 'Invented',
  },
})
function jewel() {
  const s = blank(
    'The Blue Carbuncle',
    'Novel',
    'A reading of Doyle’s published story. Compare the hotel report with the private interview. Each line is an editorial paraphrase. See Sources for the original passages.',
  )
  const c = active(s)
  const holmes = actor('Holmes', 0),
    watson = actor('Watson', 1),
    ryder = actor('James Ryder', 2),
    reader = actor('Newspaper reader', 3)
  c.cast = [holmes, watson, ryder, reader]
  const charge = record(
    'John Horner',
    'is accused of taking',
    'Blue carbuncle',
    book,
    'Newspaper clipping · charge',
    'Hotel Cosmopolitan Jewel Robbery',
  )
  const witness = record(
    'James Ryder',
    'places in the dressing room',
    'John Horner',
    book,
    'Newspaper clipping · Ryder',
    'he had shown Horner up to the dressing-room',
  )
  const denial = record(
    'John Horner',
    'is reported to have denied',
    'the accusation',
    book,
    'Newspaper clipping · Bradstreet',
    'protested his innocence in the strongest terms',
  )
  const confession = record(
    'James Ryder',
    'admits taking',
    'Blue carbuncle',
    book,
    'Baker Street · account of the geese',
    'I am myself a branded thief',
  )
  const result = record(
    'Holmes',
    'predicts',
    'collapse of the case against Horner',
    book,
    'Closing conversation with Watson',
  )
  c.facts = [charge, witness, denial, confession, result]
  const press = scene('In the newspaper', [holmes.id, watson.id, reader.id])
  press.beats = [
    beat('The newspaper reports a charge against the plumber, John Horner.', { fact: charge.id }),
    beat('Ryder says he took Horner to the room and later left him there.', { fact: witness.id }),
    beat('Bradstreet reports Horner’s protest of innocence. No jewel was found on Horner or in his rooms.', {
      fact: denial.id,
    }),
  ]
  const room = scene('Behind the door', [holmes.id, watson.id, ryder.id])
  room.beats = [
    beat('Ryder recounts what he did with the jewel and his mistake over two similar geese.', {
      fact: confession.id,
      actor: ryder.id,
    }),
  ]
  const end = scene('After Ryder leaves', [holmes.id, watson.id])
  end.beats = [
    beat('Holmes expects the case to collapse if Ryder stays away. The story ends before a court ruling.', {
      fact: result.id,
      actor: holmes.id,
    }),
  ]
  c.scenes = [press, room, end]
  return s
}

function scarf() {
  const s = blank(
    'The Amber Scarf',
    'Investigation',
    'Fictional shop robbery. Three broadcasts of one claim and an eyewitness who disputes it.',
  )
  const c = active(s)
  const porter = actor('Porter', 0),
    reporter = actor('Reporter', 1),
    host = actor('Host', 2),
    clerk = actor('Clerk', 3)
  c.cast = [porter, reporter, host, clerk]
  const id = record('The robber', 'was', 'Ellis', 'Invented witness interviews', 'Counter and call-in show')
  const garment = record('The robber', 'wore', 'Amber scarf', 'Invented shop statement', 'Counter')
  const first = beat('I thought that was Ellis. It was the scarf that did it.', {
    kind: 'Dialogue',
    actor: porter.id,
    fact: id.id,
    mode: 'Says',
  })
  const second = beat('The porter thinks it was Ellis.', {
    kind: 'Dialogue',
    actor: reporter.id,
    fact: id.id,
    mode: 'Retells',
    from: first.id,
  })
  const opening = scene('Outside the shop', [clerk.id, porter.id, reporter.id])
  opening.beats = [
    beat('Amber scarf, yes. I could see that much.', {
      kind: 'Dialogue',
      actor: clerk.id,
      mode: 'Says',
      fact: garment.id,
    }),
    first,
  ]
  const studio = scene('News desk', [reporter.id, host.id])
  studio.beats = [second]
  const live = scene('Call-in show', [clerk.id, host.id])
  live.beats = [
    beat('Our reporter says the porter recognised Ellis.', {
      kind: 'Dialogue',
      actor: host.id,
      fact: id.id,
      mode: 'Retells',
      from: second.id,
    }),
    beat('That was not Ellis. I was serving Ellis at the time.', {
      kind: 'Dialogue',
      actor: clerk.id,
      fact: id.id,
      mode: 'Denies',
    }),
  ]
  c.facts = [id, garment]
  c.scenes = [opening, studio, live]
  return s
}

function clock() {
  const s = blank(
    'The Clock in Flat Six',
    'Investigation',
    'Fictional burglary. One watch, two clocks and an envelope that changes hands off the record.',
  )
  const c = active(s)
  const luc = actor('Luc', 0),
    ana = actor('Ana', 1),
    lee = actor('Lee', 2)
  c.cast = [luc, ana, lee]
  const time = record('The watch', 'was missing by', '21:00', 'Invented interviews', 'Lobby clock and phone')
  const offset = record(
    'Lobby clock',
    'runs fast by',
    'nine minutes',
    'Invented inspection',
    'Following morning',
  )
  const custody = record('Envelope 6', 'was left by', 'Luc', 'Invented log', '21:15 · reception')
  const receipt = record('Envelope 6', 'was opened by', 'Lee', 'Invented log', '22:10 · desk')
  const gap = record('Envelope 6', 'was held in between by', 'whom?', 'Invented log', '21:15–22:10')
  gap.citation!.kind = 'Question'
  c.facts = [time, offset, custody, receipt, gap]
  const a = scene('Lobby', [luc.id, ana.id])
  a.beats = [
    beat('The watch was gone at nine by that clock.', {
      actor: luc.id,
      kind: 'Dialogue',
      mode: 'Says',
      fact: time.id,
    }),
    beat('No. At nine by my phone it was still there.', {
      actor: ana.id,
      kind: 'Dialogue',
      mode: 'Denies',
      fact: time.id,
    }),
  ]
  const b = scene('The envelope', [luc.id, lee.id])
  b.beats = [
    beat('Luc logs the watch photograph in envelope 6 at reception.', {
      actor: luc.id,
      listeners: [],
      fact: custody.id,
    }),
    beat('Lee opens an envelope marked 6 at the desk.', { actor: lee.id, listeners: [], fact: receipt.id }),
    beat('Who held the envelope between the entries?', { kind: 'Note', fact: gap.id }),
  ]
  const d = scene('Morning', [lee.id, ana.id])
  d.beats = [
    beat('They compare the lobby clock to the phone. The clock reads nine minutes ahead today.', {
      fact: offset.id,
    }),
  ]
  c.scenes = [a, b, d]
  return s
}
export const caseFiles = [
  { title: 'D.B. Cooper', description: 'FBI records · The tie, ransom and lab findings', create: cooper },
  {
    title: 'The Blue Carbuncle',
    description: 'Published fiction · A charge and a confession',
    create: jewel,
  },
  { title: 'The Amber Scarf', description: 'Fictional robbery · Mistaken identity', create: scarf },
  { title: 'The Clock in Flat Six', description: 'Fictional burglary · A custody gap', create: clock },
]
