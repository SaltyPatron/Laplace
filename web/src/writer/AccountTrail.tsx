import { useState } from 'react'
import { label, type Cut, type Moment } from './story'

// Group authored occurrences by their cited origin, never by the wording
// of the line. This is a director's view of the current cut.
export function AccountTrail({ cut, rows, jump }: { cut: Cut; rows: Moment[]; jump: (m: Moment) => void }) {
  const [focus, set] = useState('')
  const [person, follow] = useState('')
  const used = new Set(rows.map((m) => m.beat.fact))
  const facts = cut.facts.filter((f) => used.has(f.id))
  const f = facts.find((x) => x.id === focus) ?? facts[0]
  if (!f) return null
  const occurrences = rows.filter((m) => m.beat.fact === f.id).sort((a, b) => a.order - b.order)
  const sources = occurrences.filter((m) => !m.pending && m.beat.mode !== 'Retells')
  const relays = occurrences.filter((m) => !m.pending && m.beat.mode === 'Retells')
  const held = occurrences.filter((m) => m.pending)
  const conflict =
    sources.some((m) => m.beat.mode === 'Denies') && sources.some((m) => m.beat.mode !== 'Denies')
  const position = (m: Moment) => m.scene.title + ' · Beat ' + (m.scene.beats.indexOf(m.beat) + 1)
  const who = cut.cast.find((x) => x.id === person)
  const learned = who
    ? occurrences.find((m) =>
        m.memory.get(who.id)?.some((x) => x.fact.id === f.id && x.via.at(-1) === m.beat.id),
      )
    : undefined
  return (
    <section className="stack accountTrail">
      <div className="rule" />
      <h3>Who knew when?</h3>
      <label>
        Trace a fact
        <select value={f.id} onChange={(e) => set(e.target.value)}>
          {facts.map((x) => (
            <option key={x.id} value={x.id}>
              {label(x)}
            </option>
          ))}
        </select>
      </label>
      <div className="wrap">
        <span className="stamp">
          {sources.length} original {sources.length === 1 ? 'account' : 'accounts'}
        </span>
        <span className="stamp">
          {relays.length} {relays.length === 1 ? 'retelling' : 'retellings'}
        </span>
        {held.length > 0 && <span className="warn">{held.length} held for review</span>}
      </div>
      {conflict && (
        <p className="warn">
          Conflicting accounts ·{' '}
          {f.truth === 'Open' ? 'The author has left this open.' : 'Author’s ruling · ' + f.truth}
        </p>
      )}
      <label>
        Follow a performer
        <select value={person} onChange={(e) => follow(e.target.value)}>
          <option value="">Whole cast</option>
          {cut.cast.map((x) => (
            <option value={x.id} key={x.id}>
              {x.name}
            </option>
          ))}
        </select>
      </label>
      {who && (
        <p>
          {f.known.includes(who.id) && f.truth !== 'Open'
            ? who.name +
              (f.since === undefined
                ? ' starts with this information in their backstory.'
                : ' has this background from year ' + f.since + '.')
            : learned
              ? who.name + ' first receives an account at ' + position(learned) + '.'
              : who.name + ' has no supported account in this cut.'}
        </p>
      )}
      {occurrences.map((m) => {
        const view = who && m.views.get(who.id)
        const via = m.source && rows.find((x) => x.beat.id === m.source!.root)
        const state = !view
          ? ''
          : !view.perceived || !view.understands
            ? view.status
            : m.pending
              ? 'Understands the line'
              : m.beat.mode === 'Denies' || m.source?.denied
                ? 'Receives a denial'
                : 'Receives the account'
        return (
          <button key={m.beat.id} className="pick" onClick={() => jump(m)}>
            {position(m)} · {m.publicName} · {m.beat.mode}
            <span>{m.beat.text}</span>
            {state && <span>{state}</span>}
            {m.pending ? (
              <span className="warn">{m.pending}</span>
            ) : (
              via && (
                <span>
                  Original account · {via.publicName} · {position(via)}
                </span>
              )
            )}
          </button>
        )
      })}
      <p>
        Director view. Counts follow the cited lines in this cut. Repeating a claim does not corroborate it.
      </p>
    </section>
  )
}
