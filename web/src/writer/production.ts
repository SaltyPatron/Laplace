import { active, actor, beat, blank, scene, uid, type Beat, type Cut, type Scene } from './story'
import type {
  StudioTransfer,
  TurnDto,
  SessionDetail,
  TakeDto,
  EntityDto,
  ParticipantDto,
} from './studioTransfer'

export type Production = Pick<
  StudioTransfer,
  'entities' | 'sections' | 'relations' | 'properties' | 'audioCues' | 'reviews'
> & {
  source?: Pick<StudioTransfer, 'id' | 'clientWorkspaceId' | 'workPackKey' | 'visibility'>
}
export type Take = Pick<TakeDto, 'name' | 'id' | 'parentTakeId' | 'forkedAfterTurnId'> & { saved?: Beat[] }
export type Session = Omit<
  SessionDetail,
  'id' | 'title' | 'timeMarker' | 'takes' | 'turns' | 'participants'
> & {
  takes: Take[]
  participants: Omit<ParticipantDto, 'name' | 'roleLabel' | 'colorHex'>[]
}
export type Credit = Omit<
  TurnDto,
  'sceneTakeId' | 'content' | 'speakerName' | 'speakerColorHex' | 'speakerEntityId'
>
export type PerformerLink = Pick<EntityDto, 'parentEntityId' | 'ontologicalType'>

export const production = (): Production => ({
  entities: [],
  sections: [],
  relations: [],
  properties: [],
  audioCues: [],
})
export function session(order: number): Session {
  const take = { id: uid(), name: 'Take 1' }
  return {
    timelineSectionId: '',
    orderIndex: order,
    directorPrompt: '',
    participants: [],
    takes: [take],
    activeTakeId: take.id,
    deltas: [],
    startTick: order,
    endTick: order + 1,
    startLabel: '',
    endLabel: '',
    outcome: '',
  }
}
export const allBeats = (sc: Scene) => [
  ...sc.beats,
  ...(sc.session?.takes.flatMap((t) => t.saved ?? []) ?? []),
]
export const lines = (sc: Scene, t: Take) =>
  !sc.session || t.id === sc.session.activeTakeId ? sc.beats : t.saved!
export function switchTake(sc: Scene, id: string) {
  const s = sc.session!
  if (id === s.activeTakeId) return
  const target = s.takes.find((t) => t.id === id)
  if (!target?.saved?.length) throw Error('Take has no saved draft.')
  s.takes.find((t) => t.id === s.activeTakeId)!.saved = sc.beats
  sc.beats = target.saved
  delete target.saved
  s.activeTakeId = id
}
export function forkTake(sc: Scene, at: number, name: string) {
  const s = sc.session!
  const parent = s.activeTakeId
  const saved = structuredClone(sc.beats.slice(0, at + 1))
  const copies = new Map<string, string>()
  for (const b of saved) {
    copies.set(b.id, uid())
    b.id = copies.get(b.id)!
  }
  for (const b of saved) {
    b.from = copies.get(b.from) ?? b.from
    if (b.signal) b.signal.example = copies.get(b.signal.example) ?? b.signal.example
  }
  const id = uid()
  s.takes.push({ id, name, parentTakeId: parent, forkedAfterTurnId: sc.beats[at].id, saved })
  // Only changes anchored to the copied prefix can be inherited safely.
  const inherited = s.deltas.filter(
    (d) => d.sceneTakeId === parent && d.sessionTurnId && copies.has(d.sessionTurnId),
  )
  s.deltas.push(
    ...inherited.map((d) => ({
      ...d,
      id: uid(),
      sceneTakeId: id,
      sessionTurnId: copies.get(d.sessionTurnId!),
    })),
  )
  switchTake(sc, id)
}
const kinds = {
  Dialogue: 'Dialogue',
  Action: 'Action',
  Lyric: 'Lyric',
  MusicalCue: 'Sound',
  StageDirection: 'Stage direction',
  Thought: 'Thought',
  DirectorNote: 'Note',
  ImprovBeat: 'Improv',
} as const
export function fromStudio(p: StudioTransfer) {
  if (p.schema !== 'studio-project-v1' || !p.id || !Array.isArray(p.sessions))
    throw Error('Missing full Studio transfer.')
  const format =
    new Map([
      ['screenplay', 'Screenplay'],
      ['fiction', 'Novel'],
      ['campaign', 'Campaign'],
      ['forensic', 'Investigation'],
      ['music', 'Music'],
      ['comedy', 'Comedy'],
      ['history', 'History'],
    ]).get(p.workPackKey) ?? p.workPackKey
  const doc = blank(p.title, format, p.premise)
  const c = active(doc)
  const { id, workPackKey, visibility, clientWorkspaceId, relations, sections, properties, audioCues } = p
  c.production = {
    source: { id, workPackKey, visibility, clientWorkspaceId },
    reviews: p.reviews,
    relations,
    sections,
    properties,
    audioCues,
    entities: p.entities.filter((e) => e.kind !== 'Performer'),
  }
  c.cast = p.entities
    .filter((e) => e.kind === 'Performer')
    .map((e, i) => {
      const a = actor(e.name, i)
      return {
        ...a,
        id: e.id,
        role: e.roleLabel,
        bio: e.summary,
        voice: e.voiceProfile,
        languages: [],
        color: /^#[0-9a-f]{6}$/i.test(e.colorHex) ? e.colorHex : a.color,
        link: { parentEntityId: e.parentEntityId, ontologicalType: e.ontologicalType },
      }
    })
  const people = new Set(c.cast.map((a) => a.id))
  if (p.sessions.length)
    c.scenes = p.sessions.map((row) => {
      const { id, title, timeMarker, turns, takes, participants, ...other } = row
      const sc = scene(
        title,
        participants.map((x) => x.storyEntityId).filter((x) => people.has(x)),
      )
      sc.id = id
      sc.slug = timeMarker
      const details: Session = {
        ...other,
        takes: [],
        participants: participants.map((x) => ({
          id: x.id,
          storyEntityId: x.storyEntityId,
          roleInSession: x.roleInSession,
          privateWhisper: x.privateWhisper,
          isMuted: x.isMuted,
          semanticRole: x.semanticRole,
        })),
      }
      let count = 0
      for (const t of takes) {
        const ordered = turns
          .filter((x) => x.sceneTakeId === t.id)
          .sort((a, b) => a.sequenceNumber - b.sequenceNumber)
        if (ordered.length !== t.turnCount || t.isActive !== (row.activeTakeId === t.id))
          throw Error('Incomplete Studio take. Download the full transfer again.')
        count += ordered.length
        const draft = ordered.map((x) => {
          if (!Object.hasOwn(kinds, x.turnKind)) throw Error('Unknown Studio turn type.')
          const {
            id,
            sequenceNumber,
            turnKind,
            authorUserId,
            sourceKind,
            isHumanEdited,
            metadataNote,
            createdAtUtc,
          } = x
          const speaker = x.speakerEntityId ?? ''
          return beat(x.content, {
            id,
            actor: people.has(speaker) ? speaker : '',
            kind: kinds[turnKind],
            origin: {
              id,
              sequenceNumber,
              turnKind,
              authorUserId,
              sourceKind,
              isHumanEdited,
              metadataNote,
              createdAtUtc,
            },
            ...(!people.has(speaker) && speaker ? { speakerRef: speaker } : {}),
            mode: turnKind === 'Dialogue' || turnKind === 'Lyric' ? 'Says' : 'Shows',
          })
        })
        if (!draft.length) draft.push(beat())
        const take: Take = {
          id: t.id,
          name: t.name,
          parentTakeId: t.parentTakeId,
          forkedAfterTurnId: t.forkedAfterTurnId,
        }
        if (t.isActive) sc.beats = draft
        else take.saved = draft
        details.takes.push(take)
      }
      if (turns.length !== count) throw Error('Unlinked Studio turns.')
      if (!takes.length) {
        const first = session(row.orderIndex)
        details.takes = first.takes
        details.activeTakeId = first.activeTakeId
      }
      sc.session = details
      return sc
    })
  return doc
}

// Check both projections, including inactive material, before writing to the library.
export function checkProduction(c: Cut) {
  const p = c.production ?? production()
  const ids = new Set<string>()
  function unique(items: { id: string }[]) {
    if (!Array.isArray(items)) throw Error('Missing production records.')
    for (const item of items) {
      if (!item || typeof item.id !== 'string' || !item.id || ids.has(item.id))
        throw Error('Invalid production ID.')
      ids.add(item.id)
    }
  }
  for (const items of [c.cast, c.scenes, p.entities, p.sections, p.relations, p.properties, p.audioCues])
    unique(items)
  const text = (...v: unknown[]) => {
    if (v.some((x) => typeof x !== 'string')) throw Error('Invalid production field.')
  }
  unique(p.reviews ?? [])
  for (const x of p.reviews ?? []) {
    text(x.ruleKey, x.title, x.severity, x.explanation, x.suggestedFix)
    if (typeof x.isDismissed !== 'boolean') throw Error('Invalid Studio review.')
  }
  for (const x of p.entities) text(x.name, x.kind, x.summary, x.roleLabel, x.voiceProfile)
  for (const x of p.sections) text(x.title, x.sectionKind, x.notes)
  for (const x of p.properties) {
    text(x.ownerKind, x.ownerId, x.ownerName, x.key, x.value, x.valueType, x.note, x.category)
    if (!['Entity', 'Session', 'Section', 'Project', 'AudioCue'].includes(x.ownerKind))
      throw Error('Invalid property owner.')
  }
  for (const x of p.relations) text(x.fromEntityId, x.toEntityId, x.relationType, x.description)
  for (const x of p.audioCues)
    text(
      x.kind,
      x.title,
      x.keySignature,
      x.timeSignature,
      x.mood,
      x.instrumentation,
      x.chordProgression,
      x.lyricsOrCueNotes,
    )
  for (const sc of c.scenes) {
    for (const b of allBeats(sc)) {
      if (b.origin)
        text(
          b.origin.id,
          b.origin.turnKind,
          b.origin.sourceKind,
          b.origin.createdAtUtc,
          b.origin.metadataNote ?? '',
        )
    }
    const s = sc.session
    if (!s) continue
    text(s.directorPrompt, s.outcome, s.startLabel, s.endLabel)
    unique(s.takes)
    unique(s.deltas)
    unique(s.participants)
    if (!s.takes.some((t) => t.id === s.activeTakeId)) throw Error('Missing active take.')
    for (const t of s.takes) {
      text(t.name)
      if (t.id === s.activeTakeId ? t.saved !== undefined : !Array.isArray(t.saved) || !t.saved.length)
        throw Error('Invalid alternate take.')
    }
    for (const d of s.deltas) {
      text(d.deltaKind, d.payload, d.subjectEntityId)
      if (!s.takes.some((t) => t.id === d.sceneTakeId) || d.sceneSessionId !== sc.id)
        throw Error('Unlinked change.')
    }
    for (const a of s.participants) text(a.storyEntityId, a.roleInSession, a.privateWhisper)
  }
}
