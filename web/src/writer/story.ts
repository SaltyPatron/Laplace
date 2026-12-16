import { ability, access, chronology, delivery, throughBeat, type Route, type Stage } from './perspective'
import { SignalHistory, canPair, complete, display, type Reading, type Signal } from './signals'
export const formats = [
  'Screenplay',
  'Novel',
  'Campaign',
  'History',
  'Investigation',
  'Audio drama',
  'Music',
  'Comedy',
] as const
export const kinds = [
  'Dialogue',
  'Action',
  'Sound',
  'Note',
  'Disguise',
  'Lyric',
  'Stage direction',
  'Thought',
  'Improv',
] as const
export const categories = [
  'Backstory',
  'Relationship',
  'Item',
  'Magic',
  'Rule',
  'Condition',
  'History',
  'Place',
  'Event',
  'Other',
] as const
export const colors = ['#e7b66a', '#81c8c2', '#ac9ada', '#e0988e', '#8caee4', '#a4c77c']
export type Actor = {
  born?: number
  stages?: Stage[]
  id: string
  name: string
  role: string
  languages: string[]
  link?: import('./production').PerformerLink
  bio: string
  voice: string
  color: string
}
export const sourceKinds = [
  'Record',
  'Observation',
  'Interpretation',
  'Question',
  'Published fiction',
  'Invented',
] as const
export type Citation = {
  kind: (typeof sourceKinds)[number]
  url: string
  locator: string
  excerpt: string
}
export function sourceUrl(url: string) {
  try {
    const parsed = new URL(url)
    return parsed.protocol === 'https:' && !parsed.username && !parsed.password
  } catch {
    return false
  }
}
export type Fact = {
  since?: number
  citation?: Citation
  id: string
  category: string
  subject: string
  predicate: string
  target: string
  truth: 'Open' | 'True' | 'False'
  known: string[]
  source: string
  answer?: string
  question?: string
}
export type Match = {
  subject: string
  relation: string
  value: string
  claim: string
  via: string | null
  witnesses: number
  sources: string | null
}
export type Beat = {
  grammar?: import('./predications').Grammar
  signal?: Signal
  route?: Route
  id: string
  kind: (typeof kinds)[number]
  actor: string
  text: string
  language: string
  readings?: import('./Choices').Reading[]
  origin?: import('./production').Credit
  speakerRef?: string
  revised?: boolean
  newConversation?: boolean
  reviewLink?: boolean
  subtitle: string
  // null = everyone present. An empty list is private to the speaker.
  listeners: string[] | null
  fact: string
  mode: 'Says' | 'Denies' | 'Shows' | 'Retells'
  from: string
  requires: string
  cue: string
  inspiration?: Match
  seconds: number
  check?: {
    title: string
    die: number
    modifier: number
    difficulty: number
    when: string
    success: string
    failure: string
    person: string
  }
}
export type Scene = {
  year?: number
  session?: import('./production').Session
  id: string
  title: string
  slug: string
  cast: string[]
  beats: Beat[]
}
export type Cut = {
  production?: import('./production').Production
  id: string
  name: string
  scenes: Scene[]
  cast: Actor[]
  facts: Fact[]
}
export type Story = {
  id: string
  title: string
  format: string
  premise: string
  active: string
  languages?: { code: string; name: string }[]
  cuts: Cut[]
  version: 1
}
export const uid = () => crypto.randomUUID()
export const actor = (name: string, i: number): Actor => ({
  id: uid(),
  name,
  role: '',
  bio: '',
  voice: '',
  languages: ['Common'],
  color: colors[i % colors.length],
})
export const beat = (text = '', options: Partial<Beat> = {}): Beat => ({
  id: uid(),
  text,
  kind: 'Action',
  actor: '',
  language: '',
  listeners: null,
  subtitle: '',
  fact: '',
  mode: 'Shows',
  requires: '',
  from: '',
  cue: '',
  seconds: 4,
  ...options,
})
export const scene = (title: string, cast: string[]): Scene => ({
  id: uid(),
  title,
  slug: '',
  cast,
  beats: [beat()],
})
export const fact = (): Fact => ({
  id: uid(),
  category: 'Relationship',
  subject: '',
  predicate: '',
  target: '',
  known: [],
  truth: 'Open',
  source: '',
})
export const label = (f: Fact) => [f.subject, f.predicate, f.target].join(' ')
export const active = (s: Story) => s.cuts.find((c) => c.id === s.active)!
export const blank = (title: string, format: string, premise = ''): Story => {
  const cut: Cut = { id: uid(), name: 'First draft', scenes: [scene('Opening', [])], cast: [], facts: [] }
  return { id: uid(), title, format, premise, active: cut.id, cuts: [cut], version: 1 }
}
export const cloneCut = (c: Cut, name: string): Cut => ({ ...structuredClone(c), id: uid(), name })
export type Memory = {
  route?: Route
  fact: Fact
  source: string
  root: string
  mode: string
  via: string[]
  quote: string
  denied: boolean
}
export type View = {
  reading?: Reading
  reception?: string
  listener: string
  name: string
  perceived: boolean
  status: string
  route: Route
  understands: boolean
  text: string
}
export type Moment = {
  demonstration?: string
  order: number
  scope: string
  scene: Scene
  beat: Beat
  publicName: string
  views: Map<string, View>
  issues: string[]
  memory: Map<string, Memory[]>
  source?: Memory
  pending?: string
  linked?: Fact
}

// Fold the chosen cut only. Every moment keeps its own immutable view of the past.
export function replay(cut: Cut) {
  const names = new Map(cut.cast.map((c) => [c.id, c.name]))
  const memory = new Map<string, Memory[]>()
  const result = new Map<string, Moment>()
  let signals = new SignalHistory()
  let lastScope = ''
  for (const { scene, scope } of chronology(cut)) {
    if (lastScope !== scope) {
      signals = new SignalHistory()
      names.clear()
      memory.clear()
      lastScope = scope
    }
    for (const a of cut.cast) {
      const seen = [...(memory.get(a.id) ?? [])]
      if (!ability(a, scene)) {
        memory.set(a.id, [])
        continue
      }
      for (const f of cut.facts) {
        if (
          !f.known.includes(a.id) ||
          f.truth === 'Open' ||
          (f.since !== undefined && (scene.year === undefined || scene.year < f.since)) ||
          seen.some((x) => x.root === f.id)
        )
          continue
        seen.push({
          fact: f,
          source: 'Background',
          mode: 'Knows',
          root: f.id,
          via: [],
          quote: '',
          denied: f.truth === 'False',
        })
      }
      memory.set(a.id, seen)
    }
    for (const b of scene.beats) {
      const speaker = cut.cast.find((c) => c.id === b.actor)
      const linked = b.reviewLink ? undefined : cut.facts.find((f) => f.id === b.fact)
      const prior = memory.get(b.actor) ?? []
      const issues: string[] = []
      if (scope && scene.beats[0] === b)
        issues.push('Set a story year to connect this scene to the character timeline.')
      if (scene.beats[0] === b)
        for (const a of cut.cast)
          if (scene.cast.includes(a.id) && !ability(a, scene))
            issues.push(a.name + ' has no life stage at this time. Check the scene year and birth year.')
      if (b.check && b.check.person !== speaker?.name)
        issues.push('The recorded roll belongs to ' + b.check.person + '.')
      if ((b.kind === 'Dialogue' || b.kind === 'Lyric' || b.kind === 'Disguise') && !speaker)
        issues.push('Choose a performer.')
      if (speaker && !scene.cast.includes(speaker.id)) issues.push(speaker.name + ' is offstage.')
      const canAct = !speaker || access(speaker, scene, b).produce
      if (speaker && !canAct)
        issues.push(
          speaker.name +
            ' cannot use ' +
            delivery(b) +
            (b.language ? ' in ' + b.language : '') +
            ' at this time.',
        )
      const unmet = b.requires && !prior.some((x) => x.fact.id === b.requires && !x.denied)
      if (unmet) issues.push((speaker?.name || 'Speaker') + ' has no supporting account for this line yet.')
      const source =
        b.mode === 'Retells' && b.from
          ? prior.find((x) => x.via.at(-1) === b.from && x.fact.id === b.fact)
          : undefined
      const broken = b.mode === 'Retells' && !source
      if (broken) issues.push('The speaker has no matching source to retell here.')
      if (b.reviewLink) issues.push('Review the linked account after this edit.')
      else if (b.fact && !linked) issues.push('This line needs a world entry.')
      // Preserve written lines when a rewrite breaks the transmission.
      // Use the same rule for memory, evidence and new edition assertions.
      const pending = !b.fact
        ? undefined
        : b.reviewLink
          ? 'Edited account awaits review.'
          : !linked
            ? 'World entry missing.'
            : linked.citation?.kind === 'Question'
              ? 'Research question only.'
              : !b.text.trim()
                ? 'No statement yet.'
                : b.kind === 'Note' || b.kind === 'Thought'
                  ? 'Private direction.'
                  : broken
                    ? 'No matching source available to the speaker.'
                    : unmet
                      ? 'Required knowledge is unavailable at this time.'
                      : !canAct ||
                          (speaker && !scene.cast.includes(speaker.id)) ||
                          (!speaker && (b.kind === 'Dialogue' || b.kind === 'Lyric' || b.kind === 'Disguise'))
                        ? 'Speaker or language needs review.'
                        : undefined
      if (b.kind === 'Disguise' && speaker && canAct && scene.cast.includes(speaker.id))
        names.set(speaker.id, b.text.trim() || speaker.name)
      const paired = b.signal?.example ? result.get(b.signal.example) : undefined
      const demonstration = paired && paired.scope === scope && canPair(paired) ? paired : undefined
      if (b.signal && !complete(b.signal)) issues.push('Give the system a name and fill in all three signs.')
      if (b.signal?.example && !demonstration)
        issues.push('This demonstration needs an earlier supported account in the same timeline.')
      const publicName = names.get(b.actor) ?? b.kind
      const views = new Map<string, View>()
      for (const a of cut.cast) {
        const self = a.id === b.actor
        const { route, perceived, understands, status } = access(a, scene, b)
        const name = self ? a.name : publicName
        if (b.signal && perceived) {
          const reading = signals.observe(a.id, b, demonstration)
          const text = [b.text, display(b.signal), reading.meaning].filter(Boolean).join('\n')
          views.set(a.id, {
            listener: a.name,
            name,
            route,
            perceived,
            status: reading.state,
            reception: status,
            understands: !!reading.meaning,
            text,
            reading,
          })
          continue
        }
        const text = !perceived
          ? ''
          : !understands
            ? route === 'Speech' && b.language
              ? '[Speaks in ' + b.language + ']'
              : '[' + route + ' · message not understood]'
            : b.kind === 'Disguise'
              ? 'Now appears as ' + publicName + '.'
              : b.text
        views.set(a.id, { listener: a.name, name, perceived, understands, status, route, text })
        if (!understands || !linked || pending) continue
        const denied = source?.denied ?? b.mode === 'Denies'
        const origin = source?.root ?? b.id
        const mode = (b.kind === 'Dialogue' || b.kind === 'Lyric') && b.mode === 'Shows' ? 'Says' : b.mode
        const entry: Memory = {
          fact: linked,
          mode,
          root: origin,
          source: name,
          route,
          via: [...(source?.via ?? []), b.id],
          quote: b.text,
          denied,
        }
        memory.set(a.id, [...memory.get(a.id)!, entry])
      }
      if (
        b.signal?.example &&
        demonstration &&
        ![...views.values()].some((v) => v.reading?.parts.some((p) => p.some((link) => link.lesson === b.id)))
      )
        issues.push('Nobody could access both the example and this pattern.')
      result.set(b.id, {
        demonstration: demonstration?.beat.id,
        order: result.size,
        scope,
        scene,
        beat: b,
        publicName,
        views,
        issues,
        memory: new Map(memory),
        source,
        linked,
        pending,
      })
    }
  }
  return cut.scenes.flatMap((s) => s.beats.map((b) => result.get(b.id)!))
}
export const pad = (n: number) => String(n).padStart(2, '0')
export const clock = (seconds: number) => pad(Math.floor(seconds / 60)) + ':' + pad(seconds % 60)
export function projection(m: Moment, pov: string) {
  const b = m.beat
  const raw = b.signal ? [b.text, display(b.signal)].filter(Boolean).join('\n') : b.text
  if (pov === 'director') return { name: m.publicName, text: raw }
  if (pov === 'audience') {
    if (b.kind === 'Note' || b.kind === 'Thought' || b.listeners !== null) return null
    return {
      name: m.publicName,
      text: b.kind === 'Disguise' ? 'Now appears as ' + m.publicName + '.' : b.subtitle || raw,
    }
  }
  const v = m.views.get(pov)
  if (m.pending && (b.mode === 'Retells' || b.requires || m.pending === 'Speaker or language needs review.'))
    return null
  return v?.perceived ? v : null
}
export function manuscript(c: Cut, pov: string, format: string, through?: string) {
  const rows = replay(c)
  const sections: string[] = []
  let last = ''
  for (const m of throughBeat(rows, pov, through)) {
    const v = projection(m, pov)
    if (!v?.text.trim()) continue
    if (m.scene.id !== last) {
      last = m.scene.id
      // Scene headings are author metadata. Even scene titles can spoil a secret.
      const title =
        pov === 'director' || pov === 'audience'
          ? m.scene.slug || m.scene.title
          : 'Scene ' + (c.scenes.indexOf(m.scene) + 1)
      sections.push(
        format === 'Fountain' ? '.' + title.toUpperCase() : format === 'Markdown' ? '## ' + title : title,
      )
    }
    const b = m.beat
    const detail = [b.route, b.language].filter(Boolean).join(' · ')
    const lang = detail ? ' (' + detail + ')' : ''
    const subtitle = b.subtitle && pov === 'director' ? '\n[Subtitle] ' + b.subtitle : ''
    if (b.kind === 'Dialogue' || b.kind === 'Lyric') {
      sections.push(
        format === 'Fountain'
          ? '@' + v.name.toUpperCase() + '\n' + (lang ? lang.trim() + '\n' : '') + v.text + subtitle
          : format === 'Prose'
            ? b.route && b.route !== 'Speech'
              ? v.name + lang + ' — ' + v.text
              : '“' + v.text + '” ' + v.name + ' said.'
            : v.name + lang + ' — ' + v.text + subtitle,
      )
    } else
      sections.push(
        b.kind === 'Note'
          ? '[[ ' + v.text + ' ]]'
          : b.kind === 'Sound'
            ? 'SOUND — ' + v.text
            : b.route
              ? '[' + b.route + '] ' + v.text
              : v.text,
      )
  }
  return sections.join('\n\n')
}
