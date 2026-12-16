import { complete } from './signals'
import { chronology, delivery } from './perspective'
import { writerRequest } from '@writer-host'
import { productionGraph } from './productionGraph'
import { allBeats } from './production'
import { sourceFields } from './source'
import { replay, type Story, type Beat } from './story'

export type Edition = { root: string; witness: string; lineage: string; trust: number }
export type GraphResult = {
  ids: string[]
  editions: Edition[]
  records: { claim: string; context: string; occurrences: number; score: number }[]
  verified: boolean
  warning?: string | null
}
export type LanguageNames = Record<string, string[]>
export function languageNames(s: Story) {
  return [
    ...new Set(
      [
        ...(s.languages ?? []).map((l) => l.name),
        ...s.cuts.flatMap((c) => [
          ...c.cast.flatMap((a) => a.languages),
          ...c.scenes.flatMap((scene) => allBeats(scene).map((b) => b.language)),
        ]),
      ].filter((l) => l.trim()),
    ),
  ]
}
export async function languagesFor(story: Story): Promise<LanguageNames> {
  const labels = languageNames(story)
  return labels.length ? writerRequest('/languages', { method: 'POST', body: JSON.stringify(labels) }) : {}
}

export type RowRef = {
  beat: Beat
  scene: string
  person: string
  index: number
  event: number
  words?: number
  pending?: string
  account?: number
  prior?: number
  persona?: number
  listeners: string[]
}
export type Conversation = { title: string; index: number; rows: RowRef[] }
export type Thread = {
  name: string
  index: number
  profile: number
  conversations: Conversation[]
  rows: RowRef[]
}

// References exist only for the exchange with the recipe. The server submits
// ordered child handles to Laplace, never editor UUIDs or stringified hashes.
export function editionGraph(story: Story, iso: LanguageNames, historical = false) {
  const nodes: (string | number[])[] = []
  const intern = new Map<string, number>()
  const accounts = new Set<number>()
  function node(value: string | number[]) {
    if (Array.isArray(value) && value.length === 1) return value[0]
    const key = JSON.stringify(value)
    const known = intern.get(key)
    if (known !== undefined) return known
    const ref = nodes.push(value) - 1
    intern.set(key, ref)
    return ref
  }
  function group(...items: (string | number | undefined)[]) {
    const refs = items
      .filter((x): x is number | string => x !== undefined && x !== '')
      .map((x) => (typeof x === 'number' ? x : node(x)))
    if (!refs.length) throw Error('A timeline entry needs content.')
    return node(refs)
  }
  const field = (name: string, value?: string) => (value ? group(name, value) : undefined)
  const registrations = story.languages ?? []
  const mapping = registrations.map((l) => group(l.code, 'name', l.name))
  const languageTable = languageNames(story).map((label) => {
    const own = registrations.find((l) => l.name === label)
    const codes = iso[label]
    if (own) return group('author', group(own.code, 'name', label))
    return codes?.length === 1
      ? group('ISO 639', group(codes[0], 'name', label))
      : group('story language', label)
  })
  function language(label: string) {
    const own = registrations.find((l) => l.name === label)
    if (own) return group('language', own.code)
    const matches = iso[label]
    return matches?.length === 1 ? group('language', matches[0]) : group('story language', label)
  }
  const cuts = story.cuts.map((c) => {
    const moments = new Map(replay(c).map((m) => [m.beat.id, m]))
    const profiles = new Map<string, number>(),
      forms = new Map<string, number>()
    const facts = new Map(c.facts.map((f) => [f.id, group(f.subject, f.predicate, f.target)]))
    const evidence = c.facts.map((f) => {
      const cite = f.citation
      const document = cite ? group('document', field('title', f.source), field('URL', cite.url)) : undefined
      const reference = cite
        ? group(
            'citation',
            document,
            cite.kind,
            field('location', cite.locator),
            field('excerpt', cite.excerpt),
          )
        : undefined
      return { f, document, reference, relation: facts.get(f.id)! }
    })
    const sources = new Map(evidence.map((e) => [e.f.id, e.reference]))
    const prior = new Map<string, RowRef>()
    const scenes: { title: string; index: number; rows: RowRef[] }[] = []
    const ordered = chronology(c)
    const encountersByScene = new Map<number, Conversation[]>()
    const timed = c.scenes.some((s) => s.year !== undefined) || c.cast.some((a) => a.born !== undefined)
    const hasSignals = c.scenes.some((sc) => sc.beats.some((b) => b.signal))
    const conversations: Conversation[] = []
    const rows: RowRef[] = []
    const guise = new Map<string, { name: string; index: number }>()
    const person = (id: string) => profiles.get(id)
    for (const a of c.cast) {
      const formsForActor = c.scenes.flatMap((sc) =>
        sc.beats
          .filter((b) => b.kind === 'Disguise' && b.actor === a.id && b.text.trim())
          .map((b) => {
            const form = group('persona', b.text, b.fact ? facts.get(b.fact) : undefined)
            forms.set(b.id, form)
            return form
          }),
      )
      profiles.set(
        a.id,
        group(
          'performer',
          a.name,
          field('role', a.role),
          field('biography', a.bio),
          field('voice', a.voice),
          field('birth year', a.born?.toString()),
          ...(a.stages ?? []).map((stage) =>
            group(
              'life stage',
              group('from age', String(stage.age)),
              group('senses', ...stage.senses),
              group('decodes', ...stage.read),
              group('produces', ...stage.express),
              group('understands', ...stage.languages.map(language)),
            ),
          ),
          group('languages', ...a.languages.filter(Boolean).map(language)),
          group('personas', ...new Set(formsForActor)),
        ),
      )
    }
    const lore = c.facts.map((f) =>
      group(
        f.category,
        facts.get(f.id),
        f.truth,
        field('source', f.source),
        field('known from year', f.since?.toString()),
        sources.get(f.id),
        group('known to', ...f.known.map(person)),
        field('question', f.question),
        field('authored answer', f.answer),
      ),
    )
    let lastScope = ''
    ordered.forEach(({ scene: sc, index: si, scope }) => {
      if (scope !== lastScope) {
        guise.clear()
        lastScope = scope
      }
      const localConversations: Conversation[] = []
      encountersByScene.set(si, localConversations)
      const cast = group('present', ...sc.cast.map(person))
      const beats: RowRef[] = []
      let exchange: RowRef[] = []
      function closeConversation() {
        if (!exchange.length) return
        const index = group('conversation', ...exchange.map((r) => r.index))
        localConversations.push({ title: sc.title, index, rows: exchange })
        exchange = []
      }
      sc.beats.forEach((b, bi) => {
        if (b.newConversation) closeConversation()
        const a = c.cast.find((x) => x.id === b.actor)
        if (
          b.kind === 'Disguise' &&
          a &&
          sc.cast.includes(a.id) &&
          moments.get(b.id)?.views.get(a.id)?.perceived
        ) {
          const ref = forms.get(b.id)
          if (ref === undefined) guise.delete(a.id)
          else guise.set(a.id, { name: b.text, index: ref })
        }
        const mask = guise.get(b.actor)
        const recipients =
          b.listeners === null ? group('room', cast) : group('limited to', ...b.listeners.map(person))
        const words = b.text ? node(b.text) : undefined
        const roll = b.check
        const s = b.signal
        const linked =
          s && complete(s)
            ? group(group(delivery(b), s.system), 'presents', group(...s.marks))
            : facts.get(b.fact)
        const moment = moments.get(b.id)!
        const pending = historical ? undefined : moment.pending
        const source = b.from && (historical || (!pending && moment.source)) ? prior.get(b.from) : undefined
        const insp = b.inspiration
        const event = group(
          b.kind,
          group('scene', String(si + 1), 'beat', String(bi + 1)),
          cast,
          a ? group('performer', person(a.id), mask?.index) : undefined,
          recipients,
          field('story year', sc.year?.toString()),
          moment.demonstration ? group('demonstrates', prior.get(moment.demonstration)!.index) : undefined,
          timed || b.route || hasSignals
            ? group(
                'delivery',
                delivery(b),
                ...sc.cast.map((id) => {
                  const v = moment.views.get(id)!
                  // Record access to the event. A reading belongs to replay.
                  return group(person(id)!, v.reception ?? v.status)
                }),
              )
            : undefined,
          b.language ? language(b.language) : undefined,
          words === undefined ? undefined : group('text', words),
          ...(b.readings ?? []).map((x) =>
            group(
              b.text.includes(x.term) ? 'reading' : 'previous reading',
              x.term,
              x.kind,
              group(...x.parts),
            ),
          ),
          field('subtitle', b.subtitle),
          sources.get(b.fact),
          b.grammar
            ? group(
                'reviewed interpretation',
                group('passage', b.grammar.passage),
                group('relation ID', b.grammar.relation),
                group('grammar witness', b.grammar.witness),
                group('source context', b.grammar.context),
                group('grammatical claims', ...b.grammar.evidence),
                b.grammar.declaredNames?.length
                  ? group('manuscript names', ...b.grammar.declaredNames)
                  : undefined,
              )
            : undefined,
          group('seconds', String(b.seconds)),
          field('cue', b.cue),
          b.requires ? group('requires', facts.get(b.requires) ?? 'missing entry') : undefined,
          b.from && (historical || source)
            ? group('cites', source?.index ?? 'missing earlier occurrence')
            : undefined,
          roll
            ? group(
                'check',
                roll.title,
                roll.person,
                roll.when,
                String(roll.die),
                String(roll.modifier),
                String(roll.difficulty),
                roll.success,
                roll.failure,
              )
            : undefined,
          insp
            ? group(
                'research',
                insp.subject,
                insp.relation,
                insp.value,
                insp.claim,
                insp.via ?? undefined,
                insp.sources ?? undefined,
              )
            : undefined,
        )
        const account =
          linked !== undefined && !b.reviewLink && !pending && (s || words !== undefined)
            ? group(event, b.mode, linked)
            : undefined
        if (s && !complete(s))
          throw Error('Complete the sign system and all three signs in ' + sc.title + ' before recording.')
        if (account !== undefined) accounts.add(account)
        const index =
          account ?? (b.fact ? group(event, 'pending claim', b.mode, linked ?? 'missing entry') : event)
        const listeners =
          b.kind === 'Note' || b.kind === 'Thought'
            ? []
            : sc.cast.filter((x) => moment.views.get(x)?.perceived)
        const r: RowRef = {
          beat: b,
          scene: sc.title,
          person: mask?.name ?? a?.name ?? b.kind,
          index,
          event,
          words,
          account,
          pending,
          prior: source?.index,
          persona: mask?.index,
          listeners,
        }
        prior.set(b.id, r)
        beats.push(r)
        rows.push(r)
        if (b.kind === 'Dialogue') exchange.push(r)
      })
      closeConversation()
      scenes[si] = {
        title: sc.title,
        index: group(
          'scene',
          sc.title,
          field('heading', sc.slug),
          field('story year', sc.year?.toString()),
          cast,
          group('beats', ...beats.map((x) => x.index)),
        ),
        rows: beats,
      }
    })
    scenes.forEach((_, i) => conversations.push(...encountersByScene.get(i)!))
    const threads: Thread[] = c.cast.map((a) => {
      const included = rows.filter((r) => r.listeners.includes(a.id))
      const encounters = conversations.filter((e) => e.rows.some((r) => r.listeners.includes(a.id)))
      const profile = person(a.id)!
      const index = group(
        profile,
        group('participation', ...included.map((x) => x.index)),
        group('conversations', ...encounters.map((e) => e.index)),
      )
      return { name: a.name, index, profile, conversations: encounters, rows: included }
    })
    const timeline = group('timeline', ...scenes.map((s) => s.index))
    const dialogue = group('conversations', ...conversations.map((e) => e.index))
    const storyOrder = timed
      ? group(
          'story chronology',
          ...ordered.map((item) =>
            item.scope ? group('undated', scenes[item.index].index) : scenes[item.index].index,
          ),
        )
      : undefined
    const index = group(
      'cut',
      c.name,
      timeline,
      dialogue,
      group('cast', ...threads.map((t) => t.index)),
      group('world', ...lore),
      storyOrder,
      productionGraph(
        c,
        group,
        profiles,
        scenes.map((s) => s.index),
        prior,
      ),
    )
    return {
      id: c.id,
      name: c.name,
      index,
      timeline,
      dialogue,
      scenes,
      conversations,
      threads,
      rows,
      evidence,
      storyOrder,
      chronologicalScenes: ordered.map(({ index, scene }) => ({
        ...scenes[index],
        year: scene.year,
        script: index + 1,
      })),
    }
  })
  const root = group(
    group(
      story.title,
      story.format,
      field('premise', story.premise),
      group('languages', ...languageTable),
      sourceFields(story, group),
    ),
    'contains',
    group('cuts', ...cuts.map((c) => c.index)),
  )
  if (root !== nodes.length - 1) throw Error('Invalid edition order.')
  return {
    cuts,
    root,
    historical,
    iso,
    request: { project: story.id, nodes, accounts: [...accounts], languages: mapping },
  }
}
export type EditionGraph = ReturnType<typeof editionGraph>
export function exchange(
  graph: EditionGraph,
  action: 'inspect' | 'record' | 'forget',
  expected?: string,
  witness?: string,
) {
  if (graph.historical && action !== 'inspect')
    throw Error('Historical projections are for restore checks only.')
  return writerRequest<GraphResult>(
    '/editions/' + action + (witness ? '?witness=' + encodeURIComponent(witness) : ''),
    {
      method: 'POST',
      body: JSON.stringify({ ...graph.request, expected }),
    },
  )
}
