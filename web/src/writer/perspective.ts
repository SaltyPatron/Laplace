import type { Actor, Beat, Cut, Moment, Scene } from './story'

export const senses = ['Hearing', 'Sight', 'Touch'] as const
export const methods = [
  'Speech',
  'Print',
  'Visual signing',
  'Tactile signing',
  'Fingerspelling in hand',
  'Raised print',
  'Braille',
] as const
export const routes = [...methods, 'Visual event', 'Sound', 'Physical contact'] as const
export type Route = (typeof routes)[number]
export type Sense = (typeof senses)[number]
export type Method = (typeof methods)[number]
export type Stage = { age: number; senses: Sense[]; read: Method[]; express: Method[]; languages: string[] }
const sense: Record<Route, Sense> = {
  Speech: 'Hearing',
  Print: 'Sight',
  'Visual signing': 'Sight',
  'Tactile signing': 'Touch',
  'Fingerspelling in hand': 'Touch',
  'Raised print': 'Touch',
  Braille: 'Touch',
  'Visual event': 'Sight',
  Sound: 'Hearing',
  'Physical contact': 'Touch',
}
export function delivery(b: Beat): Route {
  return (
    b.route ??
    (b.kind === 'Dialogue' || b.kind === 'Lyric' ? 'Speech' : b.kind === 'Sound' ? 'Sound' : 'Visual event')
  )
}
export function encoded(route: Route): route is Method {
  return methods.some((m) => m === route)
}
export function defaultStage(languages: string[]): Stage {
  return { age: 0, senses: [...senses], read: ['Speech', 'Print'], express: ['Speech', 'Print'], languages }
}
export function ageAt(person: Actor, scene: Scene) {
  if (person.born === undefined || scene.year === undefined) return undefined
  return Math.floor(scene.year - person.born)
}
export function ability(person: Actor, scene: Scene) {
  const age = ageAt(person, scene)
  if (age !== undefined && age < 0) return undefined
  if (!person.stages?.length) return defaultStage(person.languages)
  if (age === undefined) return undefined
  return person.stages.filter((x) => x.age <= age).sort((a, b) => b.age - a.age)[0]
}
export function access(person: Actor, scene: Scene, b: Beat) {
  const stage = ability(person, scene)
  const route = delivery(b)
  const self = person.id === b.actor
  const addressed =
    scene.cast.includes(person.id) &&
    b.kind !== 'Note' &&
    b.kind !== 'Thought' &&
    (self || b.listeners === null || b.listeners.includes(person.id))
  const signal = !!stage && stage.senses.includes(sense[route])
  const symbolic = encoded(route)
  const knowsLanguage = !b.language || !!stage?.languages.includes(b.language)
  const produce = !!stage && (!symbolic || (knowsLanguage && stage.express.includes(route)))
  const perceived = addressed && !!stage && (self || signal)
  const understands =
    perceived && (!symbolic || (knowsLanguage && (self ? produce : stage.read.includes(route))))
  const status = !addressed
    ? 'Private'
    : !stage
      ? 'Outside life stage'
      : !perceived
        ? 'Inaccessible'
        : !understands
          ? route === 'Speech'
            ? 'Hears only'
            : 'Cannot decode'
          : symbolic
            ? self
              ? route === 'Speech'
                ? 'Speaks'
                : 'Communicates'
              : 'Understands'
            : sense[route] === 'Hearing'
              ? 'Hears'
              : sense[route] === 'Touch'
                ? 'Feels'
                : 'Sees'
  return { route, perceived, understands, status, produce, knowsLanguage }
}
export function checkLife(a: Actor) {
  if (a.born !== undefined && !Number.isSafeInteger(a.born)) throw Error('Invalid birth year.')
  if (a.stages === undefined) return
  if (
    !Array.isArray(a.stages) ||
    a.born === undefined ||
    !a.stages.length ||
    !a.stages.some((x) => x.age === 0) ||
    new Set(a.stages.map((x) => x.age)).size !== a.stages.length
  )
    throw Error('Use unique life stages starting at birth.')
  for (const s of a.stages) {
    if (
      !Number.isSafeInteger(s.age) ||
      s.age < 0 ||
      ![s.senses, s.read, s.express, s.languages].every(Array.isArray) ||
      !s.senses.every((x) => senses.includes(x)) ||
      ![...s.read, ...s.express].every((x) => methods.includes(x)) ||
      !s.languages.every((x) => a.languages.includes(x))
    )
      throw Error('Invalid life stage.')
  }
}
// Years are optional. Equal years use script order. If a dated cut has
// undated scenes, keep their memories local until the writer places them.
export function chronology(c: Cut) {
  const dated = c.scenes.some((sc) => sc.year !== undefined)
  return c.scenes
    .map((scene, index) => ({ scene, index, scope: dated && scene.year === undefined ? scene.id : '' }))
    .sort((a, b) => (a.scene.year ?? Infinity) - (b.scene.year ?? Infinity) || a.index - b.index)
}
export const historyAt = (rows: Moment[], m: Moment) =>
  rows.filter((r) => r.scope === m.scope && r.order <= m.order).sort((a, b) => a.order - b.order)
export function throughBeat(rows: Moment[], pov: string, through?: string) {
  if (!through) return rows
  const end = rows.find((r) => r.beat.id === through)
  if (!end) return []
  if (pov === 'audience' || pov === 'director') return rows.slice(0, rows.indexOf(end) + 1)
  return rows.filter((r) => r.scope === end.scope && r.order <= end.order)
}
