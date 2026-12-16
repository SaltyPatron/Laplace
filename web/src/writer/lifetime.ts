import { active, actor, beat, blank, cloneCut, fact, scene, type Actor } from './story'
import { defaultStage, type Stage } from './perspective'

// A fictional manuscript. The stages and learning events are authored.
export function lifetime() {
  const story = blank(
    'The Map Room',
    'Novel',
    'Jo writes a letter at twenty. Three flashbacks trace how she learned what to write. Follow Jo in Interview cast, then try the alternate cut.',
  )
  const c = active(story)
  c.name = 'The letter'
  const stages: Stage[] = [
    { age: 0, senses: ['Touch'], read: [], express: [], languages: [] },
    {
      age: 8,
      senses: ['Touch'],
      read: ['Fingerspelling in hand'],
      express: ['Fingerspelling in hand'],
      languages: ['English'],
    },
    {
      age: 15,
      senses: ['Touch'],
      read: ['Fingerspelling in hand', 'Braille'],
      express: ['Fingerspelling in hand', 'Braille'],
      languages: ['English'],
    },
    {
      age: 20,
      senses: ['Touch'],
      read: ['Fingerspelling in hand', 'Braille'],
      express: ['Fingerspelling in hand', 'Braille', 'Print'],
      languages: ['English'],
    },
  ]
  const jo: Actor = {
    ...actor('Jo', 0),
    born: 2000,
    stages,
    languages: ['English'],
    role: 'Mapmaker',
    bio: 'Jo is deafblind. She traces coastlines in relief and types letters to her cousin.',
  }
  const teacher: Actor = {
    ...actor('Bea', 1),
    born: 1970,
    languages: ['English'],
    role: 'Librarian',
    stages: [
      {
        ...defaultStage(['English']),
        express: ['Speech', 'Print', 'Fingerspelling in hand', 'Braille'],
        read: ['Speech', 'Print', 'Fingerspelling in hand', 'Braille'],
      },
    ],
  }
  const cousin = { ...actor('Cal', 2), role: 'Cousin', languages: ['English'] }
  c.cast = [jo, teacher, cousin]
  const move = {
    ...fact(),
    subject: 'The archive',
    predicate: 'moved to',
    target: 'Oak Street',
    source: 'Archive relocation notice',
    question: 'Where did the archive move?',
  }
  const service = {
    ...fact(),
    subject: 'The library',
    predicate: 'lends',
    target: 'raised maps',
    source: 'Bea’s message',
    question: 'What does the library lend?',
  }
  const job = {
    ...fact(),
    subject: 'Jo',
    predicate: 'works at',
    target: 'the map workshop',
    question: 'Where do you work?',
    answer: 'I work at the map workshop.',
    source: 'Appointment letter',
    truth: 'True' as const,
    known: [jo.id],
    since: 2019,
  }
  c.facts = [move, service, job]
  const young = { ...scene('The wooden box', [jo.id, teacher.id]), year: 2003, slug: '2003 · Age 3' }
  young.beats = [
    beat('A wooden box vibrates against Jo’s palms.', { route: 'Physical contact' }),
    beat('The music box plays a waltz.', { kind: 'Sound' }),
    beat('The library lends raised maps.', {
      kind: 'Dialogue',
      actor: teacher.id,
      language: 'English',
      route: 'Fingerspelling in hand',
      listeners: [jo.id],
      mode: 'Says',
      fact: service.id,
    }),
  ]
  const school = { ...scene('The lending desk', [jo.id, teacher.id]), year: 2008, slug: '2008 · Age 8' }
  school.beats = [
    beat('The archive is moving to Oak Street.', {
      kind: 'Dialogue',
      actor: teacher.id,
      language: 'English',
      mode: 'Says',
      route: 'Speech',
      fact: move.id,
    }),
    beat('The library lends raised maps.', {
      kind: 'Dialogue',
      actor: teacher.id,
      language: 'English',
      route: 'Fingerspelling in hand',
      listeners: [jo.id],
      mode: 'Says',
      fact: service.id,
    }),
  ]
  const teen = { ...scene('The embossed notice', [jo.id]), year: 2015, slug: '2015 · Age 15' }
  const notice = beat('The archive has moved to Oak Street.', {
    route: 'Braille',
    language: 'English',
    fact: move.id,
  })
  teen.beats = [notice]
  const adult = { ...scene('A letter to Cal', [jo.id, cousin.id]), year: 2020, slug: '2020 · Age 20' }
  adult.beats = [
    beat('I make maps now. The first one I sent you was upside down.', {
      kind: 'Dialogue',
      actor: jo.id,
      language: 'English',
      mode: 'Says',
      route: 'Print',
    }),
    beat('You’ll find the archive on Oak Street.', {
      kind: 'Dialogue',
      actor: jo.id,
      language: 'English',
      route: 'Print',
      mode: 'Retells',
      fact: move.id,
      from: notice.id,
      requires: move.id,
    }),
  ]
  c.scenes = [adult, young, school, teen]
  const alt = cloneCut(c, 'Print notice only')
  alt.scenes[3].beats[0].route = 'Print'
  alt.scenes[3].title = 'The printed notice'
  story.cuts.push(alt)
  return story
}
