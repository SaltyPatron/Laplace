import { useState } from 'react'
import type { Cut } from './story'
import { ledger } from './ledger'
import { production } from './production'

export function Tracks({
  cut,
  go,
}: {
  cut: Cut
  go: (id: string, t: 'Audio' | 'Direction' | 'Changes') => void
}) {
  const p = cut.production ?? production()
  const entities = [...cut.cast, ...p.entities]
  const [filter, pick] = useState('')
  const [tick, set] = useState(0)
  const name = (id?: string | null) => entities.find((e) => e.id === id)?.name ?? ''
  const tracks = [
    ...cut.scenes.map((sc, i) => ({
      start: sc.session?.startTick ?? i,
      end: sc.session?.endTick ?? i + 1,
      title: sc.title,
      id: sc.id,
      active:
        !filter ||
        sc.cast.includes(filter) ||
        sc.session?.participants.some((x) => x.storyEntityId === filter),
      open: () => go(sc.beats[0].id, 'Direction'),
      kind: 'Scene',
    })),
    ...p.audioCues.map((x) => ({
      start: x.startTick,
      end: x.endTick,
      title: x.title,
      id: x.id,
      active: !filter || x.linkedEntityId === filter,
      open: () => go(x.id, 'Audio'),
      kind: x.kind,
    })),
  ].sort((a, b) => a.start - b.start)
  const min = Math.min(0, ...tracks.map((t) => t.start)),
    max = Math.max(1, ...tracks.map((t) => t.end))
  const range = (from?: number | null, to?: number | null) =>
    (from == null || from <= tick) && (to == null || tick <= to)
  const state = ledger(cut, tick)
  const current = entities
    .filter((x) => !filter || x.id === filter)
    .flatMap((x) => {
      const items = Array.from(state.owner)
        .filter(([, owner]) => owner === x.id)
        .map(([id]) => name(id))
      const facts = Array.from(state.facts.get(x.id) ?? []).map(name)
      const pieces = [
        name(state.location.get(x.id)),
        state.status.get(x.id),
        items.length ? 'Holds ' + items.join(', ') : '',
        facts.length ? 'Knows ' + facts.join(', ') : '',
        state.planted.has(x.id) ? (state.paid.has(x.id) ? 'Resolved' : 'Planted') : '',
      ].filter(Boolean)
      return pieces.length
        ? [
            <p key={x.id}>
              {x.name} · {pieces.join(' · ')}
            </p>,
          ]
        : []
    })
  return (
    <div className="interview">
      <div className="stack">
        <label>
          Follow
          <select value={filter} onChange={(e) => pick(e.target.value)}>
            <option value="">All tracks</option>
            {entities.map((e) => (
              <option value={e.id} key={e.id}>
                {e.name}
              </option>
            ))}
          </select>
        </label>
        {tracks
          .filter((t) => t.active)
          .map((t) => (
            <button className="pick" key={t.id} onClick={t.open} aria-pressed={range(t.start, t.end)}>
              {t.title}
              <span>
                {t.kind} · {t.start} – {t.end}
              </span>
              <div className="tickBar">
                <i
                  style={{
                    marginLeft: (100 * (t.start - min)) / (max - min) + '%',
                    width: (100 * Math.max(0, t.end - t.start)) / (max - min) + '%',
                  }}
                />
              </div>
            </button>
          ))}
      </div>
      <div className="stack">
        <label>
          Timeline tick
          <input type="number" step="any" value={tick} onChange={(e) => set(Number(e.target.value))} />
        </label>
        {current.length > 0 && (
          <>
            <small>State at this tick</small>
            {current}
          </>
        )}
        {state.issues.map((msg, i) => (
          <p key={i} className="warn">
            {msg}
          </p>
        ))}
        <small>Properties in effect</small>
        {p.properties
          .filter(
            (x) => (!filter || x.ownerId === filter) && range(x.effectiveFromTick, x.effectiveUntilTick),
          )
          .map((x) => (
            <p key={x.id}>
              {name(x.ownerId) ||
                cut.scenes.find((y) => y.id === x.ownerId)?.title ||
                p.sections.find((y) => y.id === x.ownerId)?.title ||
                p.audioCues.find((y) => y.id === x.ownerId)?.title ||
                x.ownerName}{' '}
              · {x.key} — {x.value}
            </p>
          ))}
        <small>Relationships in the current scenes</small>
        {p.relations
          .filter(
            (x) =>
              (!filter || x.fromEntityId === filter || x.toEntityId === filter) &&
              state.order != null &&
              x.effectiveFromOrder <= state.order &&
              (x.effectiveUntilOrder == null || state.order <= x.effectiveUntilOrder),
          )
          .map((x) => (
            <p key={x.id}>
              {name(x.fromEntityId)} {x.relationType} {name(x.toEntityId)} {x.isSecret ? '· Secret' : ''}
            </p>
          ))}
        <small>Changes through this tick · active takes</small>
        {state.events
          .filter(({ d }) => !filter || d.subjectEntityId === filter || d.targetEntityId === filter)
          .map(({ d, sc }) => (
            <button
              key={d.id}
              className="pick"
              onClick={() => go(d.sessionTurnId || sc.beats[0].id, 'Changes')}
            >
              {name(d.subjectEntityId)} · {d.deltaKind} {name(d.targetEntityId)}
              <span>
                {sc.title} · {d.payload}
              </span>
            </button>
          ))}
      </div>
    </div>
  )
}
