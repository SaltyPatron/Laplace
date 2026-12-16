import type { Cut } from './story'
import { lines, production } from './production'

type Group = (...args: (string | number | undefined)[]) => number

// The working timeline owns the live accounts. Alternatives can be inspected
// through the same cut without their claims or participants entering that timeline.
export function productionGraph(
  c: Cut,
  group: Group,
  profiles: Map<string, number>,
  sceneNodes: number[],
  events: Map<string, { index: number }>,
) {
  if (!c.production && !c.cast.some((a) => a.link) && !c.scenes.some((sc) => sc.session)) return undefined
  const p = c.production ?? production()
  const refs = new Map(profiles)
  const records: number[] = []
  const ref = (id?: string | null) =>
    id ? (refs.get(id) ?? group('unresolved reference', 'missing')) : undefined
  const attr = (key: string, value?: string | number | null) =>
    value == null || value === '' ? undefined : group(key, String(value))
  const span = (start?: number | null, end?: number | null) =>
    group('range', attr('from', start), attr('until', end))
  const bind = (id: string, n: number) => {
    refs.set(id, n)
    records.push(n)
  }
  for (const e of p.entities)
    bind(
      e.id,
      group(
        e.kind,
        e.name,
        attr('type', e.ontologicalType),
        attr('role', e.roleLabel),
        attr('summary', e.summary),
        attr('voice', e.voiceProfile),
      ),
    )
  for (const x of p.sections)
    bind(x.id, group('section', x.sectionKind, x.title, attr('order', x.orderIndex), attr('notes', x.notes)))
  c.scenes.forEach((sc, i) => refs.set(sc.id, sceneNodes[i]))
  for (const x of p.audioCues)
    bind(
      x.id,
      group(
        x.kind,
        x.title,
        span(x.startTick, x.endTick),
        ref(x.sceneSessionId),
        ref(x.timelineSectionId),
        ref(x.linkedEntityId),
        attr('BPM', x.tempoBpm),
        x.keySignature,
        x.timeSignature,
        x.instrumentation,
        x.chordProgression,
        x.mood,
        x.lyricsOrCueNotes,
        x.isDiegetic ? 'in scene' : 'score',
      ),
    )
  for (const a of c.cast)
    if (a.link?.ontologicalType) records.push(group(ref(a.id), 'type', a.link.ontologicalType))
  for (const [id, parent] of [
    ...p.sections.map((x) => [x.id, x.parentSectionId]),
    ...p.entities.map((x) => [x.id, x.parentEntityId]),
    ...c.cast.map((x) => [x.id, x.link?.parentEntityId]),
    ...p.audioCues.map((x) => [x.id, x.parentAudioCueId]),
  ])
    if (parent) records.push(group(ref(id), 'parent', ref(parent)))
  for (const x of p.relations)
    records.push(
      group(
        'relationship',
        group(ref(x.fromEntityId), x.relationType, ref(x.toEntityId)),
        x.isSecret ? 'secret' : 'open',
        attr('strength', x.strength),
        x.description,
        span(x.effectiveFromOrder, x.effectiveUntilOrder),
      ),
    )
  for (const x of p.properties)
    records.push(
      group(
        x.ownerKind === 'Project' ? 'project' : ref(x.ownerId),
        'property',
        group(x.category, x.key, x.valueType, x.value),
        span(x.effectiveFromTick, x.effectiveUntilTick),
        attr('note', x.note),
      ),
    )
  for (const sc of c.scenes) {
    const s = sc.session
    if (!s) continue
    const takes = s.takes.map((t) => {
      const content = lines(sc, t).map((b, i) => {
        const n =
          events.get(b.id)?.index ??
          group(
            'alternate',
            String(i + 1),
            b.kind,
            ref(b.actor || b.speakerRef),
            b.text,
            attr('language', b.language),
            attr('delivery', b.route),
            attr('subtitle', b.subtitle),
          )
        refs.set(b.id, n)
        return n
      })
      const history = lines(sc, t).flatMap((b, i) =>
        b.origin
          ? [
              group(
                content[i],
                'source',
                group(b.origin.sourceKind, b.origin.turnKind, b.origin.createdAtUtc, b.origin.id),
                b.revised ? 'revised' : 'as imported',
              ),
            ]
          : [],
      )
      const n = group('take', t.name, group('events', ...content), ...history)
      refs.set(t.id, n)
      return n
    })
    records.push(
      group(
        'session',
        ref(sc.id),
        ref(s.timelineSectionId),
        ref(s.settingEntityId),
        span(s.startTick, s.endTick),
        attr('direction', s.directorPrompt),
        attr('outcome', s.outcome),
        s.parentSessionId ? group('parent', ref(s.parentSessionId)) : undefined,
        s.causedBySessionId ? group('caused by', ref(s.causedBySessionId)) : undefined,
        group('playing', ref(s.activeTakeId)),
        group('takes', ...takes),
        ...s.participants.map((x) =>
          group(
            'participant',
            ref(x.storyEntityId),
            x.roleInSession,
            x.semanticRole,
            x.isMuted ? 'muted' : 'enabled',
            attr('private direction', x.privateWhisper),
          ),
        ),
      ),
    )
    for (const t of s.takes)
      if (t.parentTakeId)
        records.push(group(ref(t.id), 'fork of', ref(t.parentTakeId), ref(t.forkedAfterTurnId)))
    for (const d of s.deltas)
      records.push(
        group(
          'change',
          ref(d.sceneTakeId),
          ref(d.sessionTurnId),
          attr('order', d.orderIndex),
          group(ref(d.subjectEntityId), d.deltaKind, ref(d.targetEntityId), d.payload),
        ),
      )
  }
  return group('production', ...records)
}
