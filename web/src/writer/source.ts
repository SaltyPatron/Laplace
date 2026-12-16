import { allBeats } from './production'
import type { Story } from './story'

// Keep the editor projection reversible. References are local ordinals within
// each cut. A fresh browser can therefore rebuild links without knowing UUIDs.
export function sourceFields(story: Story, group: (...fields: (string | number)[]) => number) {
  const doc = structuredClone(story)
  doc.id = 'project'
  doc.cuts.forEach((cut, index) => {
    if (doc.active === cut.id) doc.active = 'cut ' + index
    cut.id = 'cut ' + index
    const handles = (kind: string, items: { id: string }[]) => {
      const ids = new Map<string, string>()
      function ref(id: string) {
        if (!id) return id
        if (!ids.has(id)) ids.set(id, kind + ' ' + ids.size)
        return ids.get(id)!
      }
      items.forEach((x) => {
        x.id = ref(x.id)
      })
      return ref
    }
    const actor = handles('actor', cut.cast)
    const fact = handles('fact', cut.facts)
    const beat = handles('beat', cut.scenes.flatMap(allBeats))
    const scene = handles('scene', cut.scenes)
    const p = cut.production
    const section = handles('section', p?.sections ?? [])
    const cue = handles('cue', p?.audioCues ?? [])
    const entities = new Set(p?.entities.map((e) => e.id))
    const other = handles('entity', p?.entities ?? [])
    const entity = (id: string) => (entities.has(id) ? other(id) : actor(id))
    const take = handles(
      'take',
      cut.scenes.flatMap((sc) => sc.session?.takes ?? []),
    )
    handles(
      'participant',
      cut.scenes.flatMap((sc) => sc.session?.participants ?? []),
    )
    handles(
      'change',
      cut.scenes.flatMap((sc) => sc.session?.deltas ?? []),
    )
    handles('relation', p?.relations ?? [])
    handles('assignment', p?.properties ?? [])
    handles('review', p?.reviews ?? [])
    for (const x of p?.reviews ?? []) {
      if (x.sceneSessionId) x.sceneSessionId = scene(x.sceneSessionId)
      if (x.storyEntityId) x.storyEntityId = entity(x.storyEntityId)
      if (x.sessionTurnId) x.sessionTurnId = beat(x.sessionTurnId)
    }
    for (const a of cut.cast)
      if (a.link?.parentEntityId) a.link.parentEntityId = entity(a.link.parentEntityId)
    if (p) {
      for (const e of p.entities) if (e.parentEntityId) e.parentEntityId = entity(e.parentEntityId)
      for (const x of p.relations) {
        x.fromEntityId = entity(x.fromEntityId)
        x.toEntityId = entity(x.toEntityId)
      }
      for (const x of p.sections) if (x.parentSectionId) x.parentSectionId = section(x.parentSectionId)
      for (const x of p.audioCues) {
        if (x.parentAudioCueId) x.parentAudioCueId = cue(x.parentAudioCueId)
        if (x.sceneSessionId) x.sceneSessionId = scene(x.sceneSessionId)
        if (x.timelineSectionId) x.timelineSectionId = section(x.timelineSectionId)
        if (x.linkedEntityId) x.linkedEntityId = entity(x.linkedEntityId)
      }
      for (const x of p.properties) {
        const resolve = {
          Entity: entity,
          Session: scene,
          Section: section,
          AudioCue: cue,
          Project: () => 'project',
        }
        x.ownerId = resolve[x.ownerKind](x.ownerId)
      }
    }
    for (const f of cut.facts) f.known = f.known.map(actor)
    for (const sc of cut.scenes) {
      sc.cast = sc.cast.map(actor)
      const s = sc.session
      if (s) {
        if (s.activeTakeId) s.activeTakeId = take(s.activeTakeId)
        if (s.settingEntityId) s.settingEntityId = entity(s.settingEntityId)
        if (s.parentSessionId) s.parentSessionId = scene(s.parentSessionId)
        if (s.causedBySessionId) s.causedBySessionId = scene(s.causedBySessionId)
        s.timelineSectionId = section(s.timelineSectionId)
        for (const x of s.participants) x.storyEntityId = entity(x.storyEntityId)
        for (const x of s.takes) {
          if (x.parentTakeId) x.parentTakeId = take(x.parentTakeId)
          if (x.forkedAfterTurnId) x.forkedAfterTurnId = beat(x.forkedAfterTurnId)
        }
        for (const x of s.deltas) {
          x.sceneSessionId = scene(x.sceneSessionId)
          x.sceneTakeId = take(x.sceneTakeId)
          if (x.sessionTurnId) x.sessionTurnId = beat(x.sessionTurnId)
          x.subjectEntityId = entity(x.subjectEntityId)
          if (x.targetEntityId) x.targetEntityId = entity(x.targetEntityId)
        }
      }
      for (const b of allBeats(sc)) {
        if (b.speakerRef) b.speakerRef = entity(b.speakerRef)
        b.actor = actor(b.actor)
        if (b.listeners) b.listeners = b.listeners.map(actor)
        b.fact = fact(b.fact)
        b.requires = fact(b.requires)
        b.from = beat(b.from)
        if (b.signal) b.signal.example = beat(b.signal.example)
      }
    }
  })
  function encode(value: unknown): number {
    if (value === null) return group('literal', 'null')
    if (typeof value === 'string') return value ? group('string', value) : group('literal', 'empty')
    if (typeof value === 'number' || typeof value === 'boolean') return group('literal', String(value))
    if (Array.isArray(value))
      return value.length ? group('list', ...value.map(encode)) : group('literal', 'list')
    if (!value || typeof value !== 'object') throw Error('Unsupported project field.')
    const entries = Object.entries(value)
      .filter(([, v]) => v !== undefined)
      .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    return entries.length
      ? group('record', ...entries.flatMap(([k, v]) => [k, encode(v)]))
      : group('literal', 'record')
  }
  return group('editor v1', encode(doc))
}
