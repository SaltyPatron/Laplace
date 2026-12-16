import { useState } from 'react'
import { Plus, GitBranch, Check } from 'lucide-react'
import { type Cut, uid } from './story'
import { production, session, forkTake, switchTake, lines, allBeats } from './production'
import type { PropertyOwnerKind } from './studioTransfer'
import { Tracks } from './Tracks'

const tabs = [
  'Takes',
  'Direction',
  'Changes',
  'Outline',
  'World',
  'Relationships',
  'Properties',
  'Audio',
  'Tracks',
] as const
type Tab = (typeof tabs)[number]
type Option = { id: string; name: string }
const options = (...names: string[]) => names.map((name) => ({ id: name, name }))
const named = (x: { id: string; title: string }) => ({ id: x.id, name: x.title })
const deltaKinds = options(
  'MovedTo',
  'LearnedFact',
  'ForgotFact',
  'AcquiredElement',
  'LostElement',
  'RelationshipChanged',
  'StatusChanged',
  'MotifPlanted',
  'MotifPaidOff',
  'KeyOrTempoChanged',
  'Custom',
)

export function linked(c: Cut, id: string) {
  const p = c.production
  return (
    c.scenes.some((sc) => {
      const s = sc.session
      return (
        s?.participants.some((x) => x.storyEntityId === id) ||
        s?.parentSessionId === id ||
        s?.causedBySessionId === id ||
        s?.settingEntityId === id ||
        s?.timelineSectionId === id ||
        s?.deltas.some(
          (x) => x.targetEntityId === id || x.subjectEntityId === id || x.sessionTurnId === id,
        ) ||
        s?.takes.some((t) => t.forkedAfterTurnId === id || t.parentTakeId === id) ||
        allBeats(sc).some((b) => b.actor === id || b.listeners?.includes(id) || b.speakerRef === id)
      )
    }) ||
    c.cast.some((a) => a.link?.parentEntityId === id) ||
    p?.entities.some((e) => e.parentEntityId === id) ||
    p?.relations.some((x) => x.fromEntityId === id || x.toEntityId === id) ||
    p?.sections.some((x) => x.parentSectionId === id) ||
    p?.properties.some((x) => x.ownerId === id) ||
    p?.audioCues.some((x) =>
      [x.linkedEntityId, x.parentAudioCueId, x.timelineSectionId, x.sceneSessionId].includes(id),
    )
  )
}

export function Production({
  cut,
  sceneId,
  beatId,
  save,
  go,
}: {
  cut: Cut
  sceneId: string
  beatId: string
  save: (c: Cut, group?: string) => void
  go: (id: string) => void
}) {
  const [tab, choose] = useState<Tab>('Takes')
  const [selected, pick] = useState('')
  const [query, search] = useState('')
  const [forkName, name] = useState('')
  // Edit a fresh cut so the undo history keeps its original object graph.
  const c = structuredClone(cut)
  const p = c.production ?? production()
  const sc = c.scenes.find((x) => x.id === sceneId)!
  const s = sc.session ?? session(c.scenes.indexOf(sc))
  const active = s.takes.find((t) => t.id === s.activeTakeId)!
  const people = [...c.cast, ...p.entities].map((x) => ({ id: x.id, name: x.name }))
  const scenes = c.scenes.map(named)
  const sections = p.sections.map(named)
  const cues = p.audioCues.map(named)
  const owners: Record<PropertyOwnerKind, Option[]> = {
    Project: [{ id: p.source?.id ?? 'project', name: 'This project' }],
    Entity: people,
    Session: scenes,
    Section: sections,
    AudioCue: cues,
  }
  const who = (id?: string | null) => people.find((a) => a.id === id)?.name ?? 'Unknown'
  function commit(group = '') {
    if (tab === 'Takes' || tab === 'Direction' || tab === 'Changes') sc.session = s
    else c.production = p
    save(c, group)
  }
  function field<T extends object>(
    obj: T,
    key: keyof T,
    title: string,
    mode: 'text' | 'note' | 'flag' | 'number' | 'optional' | Option[] = 'text',
    required = false,
  ) {
    const value = obj[key]
    const set = (v: unknown) => {
      Object.assign(obj, { [key]: v })
      commit('production-' + tab + selected + String(key))
    }
    const val = String(value ?? '')
    if (mode === 'flag')
      return (
        <label className="row">
          <input type="checkbox" checked={!!value} onChange={(e) => set(e.target.checked)} />
          {title}
        </label>
      )
    return (
      <label>
        {title}
        {Array.isArray(mode) ? (
          <select value={val} onChange={(e) => set(e.target.value || null)}>
            {!required && <option value="">None</option>}
            {val && !mode.some((x) => x.id === val) && <option value={val}>{val}</option>}
            {mode.map((x) => (
              <option key={x.id} value={x.id}>
                {x.name}
              </option>
            ))}
          </select>
        ) : mode === 'note' ? (
          <textarea rows={3} value={val} onChange={(e) => set(e.target.value)} />
        ) : mode === 'text' ? (
          <input value={val} onChange={(e) => set(e.target.value)} />
        ) : (
          <input
            type="number"
            step="any"
            value={val}
            onChange={(e) =>
              set(e.target.value === '' && mode === 'optional' ? null : Number(e.target.value))
            }
          />
        )}
      </label>
    )
  }
  function collection<T extends { id: string }>(
    items: T[],
    label: string,
    create: () => T,
    describe: (x: T) => string,
    editor: (x: T) => React.ReactNode,
    canAdd = true,
    show: (x: T) => boolean = () => true,
  ) {
    const shown = items.filter((x) => show(x) && describe(x).toLowerCase().includes(query.toLowerCase()))
    const row = shown.find((x) => x.id === selected) ?? shown[0]
    return (
      <div className="interview">
        <div className="stack">
          <div className="row">
            <input
              className="grow"
              aria-label="Filter records"
              placeholder="Find in this list"
              value={query}
              onChange={(e) => search(e.target.value)}
            />
            <button
              className="btn"
              disabled={!canAdd}
              onClick={() => {
                const item = create()
                items.push(item)
                pick(item.id)
                search('')
                commit()
              }}
            >
              <Plus />
              Add {label}
            </button>
          </div>
          {!canAdd && <p>Add a performer or world entry first.</p>}
          {shown.map((x) => (
            <button className="pick" key={x.id} aria-pressed={x === row} onClick={() => pick(x.id)}>
              {describe(x) || 'Untitled'}
            </button>
          ))}
        </div>
        {row ? (
          <div className="stack">
            {editor(row)}
            {linked(c, row.id) ? (
              <p>Remove links to this record before deleting it.</p>
            ) : (
              <button
                className="link"
                onClick={() => {
                  if (confirm('Remove this ' + label + ' from the cut?')) {
                    items.splice(items.indexOf(row), 1)
                    pick('')
                    commit()
                  }
                }}
              >
                Remove {label}
              </button>
            )}
          </div>
        ) : (
          <p>{query ? 'No matches.' : 'No records yet.'}</p>
        )}
      </div>
    )
  }
  const time = (x: { startTick: number; endTick: number }) => (
    <>
      <div className="grid2">
        {field(x, 'startTick', 'Start tick', 'number')}
        {field(x, 'endTick', 'End tick', 'number')}
      </div>
      {x.endTick < x.startTick && <p role="alert">End precedes start.</p>}
    </>
  )
  function body() {
    switch (tab) {
      case 'Takes':
        return (
          <div className="interview">
            <div className="stack">
              <small>
                {sc.title} · {s.takes.length} takes
              </small>
              {s.takes.map((t) => (
                <button
                  className="pick"
                  key={t.id}
                  aria-pressed={t === active}
                  onClick={() => {
                    if (t === active) return
                    sc.session = s
                    switchTake(sc, t.id)
                    commit()
                    go(sc.beats[0].id)
                  }}
                >
                  {t.name}
                  {t === active && <Check />}
                  <span>
                    {lines(sc, t).length} beats{' '}
                    {t.parentTakeId ? ' · from ' + s.takes.find((x) => x.id === t.parentTakeId)?.name : ''}
                  </span>
                </button>
              ))}
              {field(active, 'name', 'Take name')}
              <label>
                Alternate take name
                <input value={forkName} onChange={(e) => name(e.target.value)} placeholder="Another ending" />
              </label>
              <button
                className="btn primary"
                disabled={!forkName.trim()}
                onClick={() => {
                  sc.session = s
                  forkTake(
                    sc,
                    sc.beats.findIndex((b) => b.id === beatId),
                    forkName.trim(),
                  )
                  commit()
                  name('')
                  go(sc.beats.at(-1)!.id)
                }}
              >
                <GitBranch />
                Fork through selected beat
              </button>
              {s.takes.length > 1 && !s.takes.some((t) => t.parentTakeId === active.id) && (
                <button
                  className="link"
                  onClick={() => {
                    if (!confirm('Remove this take and its changes? You can undo this from the desk.')) return
                    sc.session = s
                    switchTake(sc, s.takes.find((t) => t !== active)!.id)
                    s.takes = s.takes.filter((t) => t !== active)
                    s.deltas = s.deltas.filter((d) => d.sceneTakeId !== active.id)
                    commit()
                    go(sc.beats[0].id)
                  }}
                >
                  Remove current take
                </button>
              )}
              <p>
                Includes earlier beats and their linked changes. Unanchored changes stay on the original take.
              </p>
            </div>
            <div className="stack">
              <small>Playing · {active.name}</small>
              {sc.beats.map((b, i) => (
                <button className="pick" key={b.id} aria-pressed={b.id === beatId} onClick={() => go(b.id)}>
                  {i + 1} · {b.actor ? who(b.actor) : b.kind} · {b.text || 'Blank beat'}
                  {b.origin && (
                    <span>
                      Studio · {b.origin.turnKind} · {b.origin.sourceKind} · {b.origin.createdAtUtc}{' '}
                      {b.origin.isHumanEdited ? ' · edited in Studio' : ''}{' '}
                      {b.revised ? ' · revised here' : ''} {b.origin.metadataNote}
                    </span>
                  )}
                </button>
              ))}
            </div>
          </div>
        )
      case 'Direction':
        return (
          <div className="interview">
            <div className="stack">
              {field(s, 'directorPrompt', 'Private direction', 'note')}
              {field(s, 'outcome', 'Outcome', 'note')}
              {field(s, 'timelineSectionId', 'Section', sections)}
              {field(s, 'settingEntityId', 'Setting', people)}
              {field(
                s,
                'parentSessionId',
                'Parent scene',
                scenes.filter((x) => x.id !== sc.id),
              )}
              {field(
                s,
                'causedBySessionId',
                'Caused by',
                scenes.filter((x) => x.id !== sc.id),
              )}
              {field(s, 'orderIndex', 'Story order', 'number')}
              {time(s)}
              <div className="grid2">
                {field(s, 'startLabel', 'Start label')}
                {field(s, 'endLabel', 'End label')}
              </div>
            </div>
            <div className="stack">
              <small>Participant notes · director only</small>
              <p>
                Private instructions and mute flags stay with the scene. Use the scene editor to change who is
                present.
              </p>
              {people
                .filter((a) => !s.participants.some((x) => x.storyEntityId === a.id))
                .map((a) => (
                  <button
                    key={a.id}
                    className="btn"
                    onClick={() => {
                      s.participants.push({
                        id: uid(),
                        storyEntityId: a.id,
                        roleInSession: '',
                        privateWhisper: '',
                        isMuted: false,
                        semanticRole: 'Agent',
                      })
                      commit()
                    }}
                  >
                    Add direction for {a.name}
                  </button>
                ))}
              {s.participants.map((x) => (
                <section key={x.id} className="stack">
                  <strong>{who(x.storyEntityId)}</strong>
                  {field(x, 'roleInSession', 'Role')}
                  {field(x, 'semanticRole', 'Semantic role')}
                  {field(x, 'privateWhisper', 'Private whisper', 'note')}
                  {field(x, 'isMuted', 'Muted', 'flag')}
                  <button
                    className="link"
                    onClick={() => {
                      if (confirm('Remove these instructions?')) {
                        s.participants = s.participants.filter((y) => x !== y)
                        commit()
                      }
                    }}
                  >
                    Remove instructions
                  </button>
                </section>
              ))}
            </div>
          </div>
        )
      case 'Changes':
        return collection(
          s.deltas,
          'change',
          () => ({
            id: uid(),
            sceneSessionId: sc.id,
            sceneTakeId: active.id,
            sessionTurnId: beatId,
            subjectEntityId: people[0].id,
            deltaKind: 'StatusChanged',
            payload: '',
            orderIndex: s.deltas.length,
          }),
          (x) => who(x.subjectEntityId) + ' · ' + x.deltaKind + ' ' + x.payload,
          (x) => (
            <>
              <small>
                {sc.title} · {active.name}
              </small>
              {field(
                x,
                'sessionTurnId',
                'Beat',
                sc.beats.map((b, i) => ({ id: b.id, name: i + 1 + ' · ' + b.text })),
              )}
              {field(x, 'subjectEntityId', 'Subject', people, true)}
              {field(x, 'deltaKind', 'Change', deltaKinds, true)}
              {field(x, 'targetEntityId', 'Target', people)}
              {field(x, 'payload', 'Details', 'note')}
              {field(x, 'orderIndex', 'Order', 'number')}
            </>
          ),
          !!people.length,
          (x) => x.sceneTakeId === active.id,
        )
      case 'Outline':
        return collection(
          p.sections,
          'section',
          () => ({
            id: uid(),
            orderIndex: p.sections.length,
            sectionKind: 'Act',
            title: 'New section',
            notes: '',
          }),
          (x) => x.orderIndex + ' · ' + x.title,
          (x) => (
            <>
              {field(x, 'title', 'Section title')}
              {field(x, 'sectionKind', 'Section type')}
              {field(
                x,
                'parentSectionId',
                'Parent section',
                sections.filter((y) => y.id !== x.id),
              )}
              {field(x, 'orderIndex', 'Order', 'number')}
              {field(x, 'notes', 'Outline notes', 'note')}
              {c.scenes
                .filter((sc) => sc.session?.timelineSectionId === x.id)
                .map((sc) => (
                  <button
                    key={sc.id}
                    className="pick"
                    onClick={() => {
                      go(sc.beats[0].id)
                      choose('Direction')
                    }}
                  >
                    {sc.title}
                  </button>
                ))}
            </>
          ),
        )
      case 'World':
        return collection(
          p.entities,
          'entry',
          () => ({
            id: uid(),
            kind: 'Setting' as const,
            name: 'New entry',
            roleLabel: '',
            summary: '',
            voiceProfile: '',
            colorHex: '#81c8c2',
          }),
          (x) => x.kind + ' · ' + x.name,
          (x) => (
            <>
              {field(x, 'name', 'Name')}
              {field(x, 'kind', 'Kind', options('Setting', 'Element', 'Fact', 'Group', 'Thread'), true)}
              {field(
                x,
                'parentEntityId',
                'Parent',
                people.filter((y) => y.id !== x.id),
              )}
              {field(x, 'ontologicalType', 'Type')}
              {field(x, 'roleLabel', 'Role')}
              {field(x, 'summary', 'Summary', 'note')}
              {field(x, 'voiceProfile', 'Voice')}
              {field(x, 'colorHex', 'Color')}
            </>
          ),
        )
      case 'Relationships':
        return collection(
          p.relations,
          'relationship',
          () => ({
            id: uid(),
            fromEntityId: people[0].id,
            toEntityId: (people[1] ?? people[0]).id,
            relationType: 'Knows',
            description: '',
            strength: 1,
            isSecret: false,
            effectiveFromOrder: 0,
          }),
          (x) => who(x.fromEntityId) + ' ' + x.relationType + ' ' + who(x.toEntityId),
          (x) => (
            <>
              {field(x, 'fromEntityId', 'From', people, true)}
              {field(x, 'relationType', 'Relationship')}
              {field(x, 'toEntityId', 'To', people, true)}
              {field(x, 'description', 'Description', 'note')}
              {field(x, 'isSecret', 'Secret', 'flag')}
              {field(x, 'strength', 'Strength', 'number')}
              <div className="grid2">
                {field(x, 'effectiveFromOrder', 'From order', 'number')}
                {field(x, 'effectiveUntilOrder', 'Until order', 'optional')}
              </div>
            </>
          ),
          !!people.length,
        )
      case 'Properties':
        return collection(
          p.properties,
          'property',
          () => ({
            id: uid(),
            contentHash: '',
            ownerKind: 'Project' as const,
            ownerId: owners.Project[0].id,
            ownerName: 'This project',
            key: 'Attribute',
            value: '',
            valueType: 'Text',
            note: '',
            category: '',
            sharedCount: 1,
          }),
          (x) => x.key + ' · ' + x.value,
          (x) => (
            <>
              <label>
                Applies to
                <select
                  value={x.ownerKind}
                  onChange={(e) => {
                    x.ownerKind = e.target.value as PropertyOwnerKind
                    x.ownerId = owners[x.ownerKind][0].id
                    commit()
                  }}
                >
                  {(Object.keys(owners) as PropertyOwnerKind[]).map((k) => (
                    <option key={k} disabled={!owners[k].length}>
                      {k}
                    </option>
                  ))}
                </select>
              </label>
              {x.ownerKind !== 'Project' && field(x, 'ownerId', 'Owner', owners[x.ownerKind], true)}
              {field(x, 'category', 'Category')}
              {field(x, 'key', 'Property name')}
              {field(x, 'value', 'Value')}
              {field(x, 'valueType', 'Value type')}
              {field(x, 'note', 'Note', 'note')}
              <div className="grid2">
                {field(x, 'effectiveFromTick', 'From tick', 'optional')}
                {field(x, 'effectiveUntilTick', 'Until tick', 'optional')}
              </div>
              {x.contentHash && (
                <p>
                  Studio source · {x.contentHash} · {x.sharedCount} original uses
                </p>
              )}
            </>
          ),
        )
      case 'Audio':
        return collection(
          p.audioCues,
          'cue',
          () => ({
            id: uid(),
            kind: 'Score' as const,
            title: 'New cue',
            startTick: s.startTick,
            endTick: s.endTick,
            sceneSessionId: sc.id,
            keySignature: '',
            timeSignature: '',
            instrumentation: '',
            mood: '',
            chordProgression: '',
            lyricsOrCueNotes: '',
            isDiegetic: false,
            colorHex: '#81c8c2',
          }),
          (x) => x.startTick + ' · ' + x.title,
          (x) => (
            <>
              {field(x, 'title', 'Cue title')}
              {field(
                x,
                'kind',
                'Kind',
                options('Score', 'Song', 'Leitmotif', 'SoundEffect', 'Ambience', 'VocalTrack', 'Instrument'),
                true,
              )}
              {time(x)}
              {field(x, 'sceneSessionId', 'Scene', scenes)}
              {field(x, 'timelineSectionId', 'Section', sections)}
              {field(
                x,
                'parentAudioCueId',
                'Parent cue',
                cues.filter((y) => y.id !== x.id),
              )}
              {field(x, 'linkedEntityId', 'Linked to', people)}
              <div className="grid2">
                {field(x, 'tempoBpm', 'Tempo (BPM)', 'optional')}
                {field(x, 'timeSignature', 'Meter')}
              </div>
              {field(x, 'keySignature', 'Key')}
              {field(x, 'chordProgression', 'Chords')}
              {field(x, 'instrumentation', 'Instrumentation')}
              {field(x, 'mood', 'Mood')}
              {field(x, 'lyricsOrCueNotes', 'Lyrics or cue notes', 'note')}
              {field(x, 'isDiegetic', 'Heard in the scene', 'flag')}
              {field(x, 'colorHex', 'Color')}
            </>
          ),
        )
      case 'Tracks':
        return (
          <Tracks
            cut={c}
            go={(id, t) => {
              if (t === 'Audio') pick(id)
              else go(id)
              choose(t)
            }}
          />
        )
    }
  }
  return (
    <div className="stack production">
      <div className="wrap">
        {tabs.map((t) => (
          <button
            key={t}
            className={'btn' + (tab === t ? ' primary' : '')}
            onClick={() => {
              pick('')
              search('')
              choose(t)
            }}
          >
            {t}
          </button>
        ))}
      </div>
      <small>
        {sc.title} · {active.name} · {c.name}
      </small>
      {body()}
    </div>
  )
}
