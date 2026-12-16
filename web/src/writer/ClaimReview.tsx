import { useEffect, useState } from 'react'
import {
  analyze,
  available,
  applyReadings,
  canDivide,
  type Candidate,
  type Selection,
  type Grammar,
} from './predications'
import { replay, type Beat, type Cut, type Moment } from './story'
import { historyAt } from './perspective'

export function GrammarSource({ g }: { g: Grammar }) {
  return (
    <details className="pathRow">
      <summary>Grammar evidence · Universal Dependencies</summary>
      <p>The source illustrates the grammar. The manuscript supplies the claim.</p>
      {!!g.declaredNames?.length && <p>Names supplied by the manuscript · {g.declaredNames.join(' · ')}</p>}
      {g.example && <blockquote>{g.example}</blockquote>}
      <small>Source witness</small>
      <code>{g.witness}</code>
      <small>Source sentence</small>
      <code>{g.context}</code>
      <small>Role and dependency claims</small>
      {g.evidence.map((id, i) => (
        <code key={i}>{id}</code>
      ))}
      <small>Proposed relation</small>
      <code>{g.relation}</code>
    </details>
  )
}
type Result = Selection & { line: Beat; title: string }
type Props = {
  languages: string[]
  cut: Cut
  current: Moment
  commit: (data: Pick<Cut, 'scenes' | 'facts'>) => void
}
export function ClaimReview({ cut, current, commit, languages }: Props) {
  const [scope, choose] = useState('Beat')
  const [items, put] = useState<Result[]>([])
  const [status, show] = useState('')
  const [error, fail] = useState('')
  const [busy, mark] = useState(false)
  const lines = cut.scenes
    .filter((sc) => scope === 'Cut' || sc.id === current.scene.id)
    .flatMap((sc) => sc.beats.map((line, i) => ({ line, title: sc.title + ' · beat ' + (i + 1) })))
    .filter(({ line }) => scope !== 'Beat' || line.id === current.beat.id)
  const ready = lines.filter(({ line }) => available(line))
  const [cancel, setCancel] = useState<AbortController>()
  useEffect(() => () => cancel?.abort(), [cancel])
  async function read() {
    const controller = new AbortController()
    setCancel(controller)
    put([])
    fail('')
    mark(true)
    const moments = replay(cut)
    const cache = new Map<string, Selection['parts']>()
    try {
      for (const [index, { line, title }] of ready.entries()) {
        show('Reading ' + (index + 1) + ' of ' + ready.length + ' · ' + title)
        const at = moments.find((m) => m.beat.id === line.id)!
        const guises = historyAt(moments, at)
          .filter((m) => m.beat.kind === 'Disguise' && m.beat.actor && m.views.get(m.beat.actor)?.perceived)
          .map((m) => m.publicName)
        const names = Array.from(
          new Set(
            [...cut.cast.flatMap((c) => [c.name, ...c.languages]), ...languages, ...guises].filter(
              (n) => n.trim() && line.text.includes(n),
            ),
          ),
        )
        const key = JSON.stringify([line.text, names])
        const parts = cache.get(key) ?? (await analyze(line.text, names, controller.signal))
        controller.signal.throwIfAborted()
        cache.set(key, parts)
        put((prev) => [...prev, { line, title, text: line.text, parts, choices: new Map() }])
      }
      show('Reviewed ' + ready.length + (ready.length === 1 ? ' eligible beat.' : ' eligible beats.'))
    } catch (e) {
      show('')
      fail(controller.signal.aborted ? 'Stopped. Completed readings are still available.' : String(e))
    } finally {
      mark(false)
    }
  }
  const selected = items.filter((item) => item.choices.size > 0)
  const count = selected.reduce((n, x) => n + x.choices.size, 0)
  function toggle(item: Result, index: number, candidate: Candidate) {
    const choices = new Map(item.choices)
    if (choices.get(index) === candidate) choices.delete(index)
    else {
      if (!canDivide(item.line, item.parts)) choices.clear()
      choices.set(index, candidate)
    }
    put(items.map((x) => (x === item ? { ...x, choices } : x)))
  }
  return (
    <div className="stack">
      <p>
        Find claims in unlinked action and dialogue. Laplace reads the original sentences and looks for
        witnessed grammatical patterns. Choose which readings to add as open world entries.
      </p>
      <div className="row">
        {['Beat', 'Scene', 'Cut'].map((x) => (
          <button
            key={x}
            disabled={busy}
            className="chip"
            aria-pressed={x === scope}
            onClick={() => {
              choose(x)
              put([])
              show('')
              fail('')
            }}
          >
            {x}
          </button>
        ))}
        <span>
          {ready.length} of {lines.length} eligible
        </span>
      </div>
      <p>
        Laplace receives the eligible text and any matching names from the cast, languages or earlier guises.
        Recording an edition is separate.
      </p>
      {busy ? (
        <button className="btn" onClick={() => cancel?.abort()}>
          Stop reading
        </button>
      ) : (
        <button disabled={!ready.length} className="btn primary" onClick={read}>
          Analyze text
        </button>
      )}
      {status && <span role="status">{status}</span>}
      {error && (
        <p role="alert" className="warn">
          {error}
        </p>
      )}
      {items.map((item) => (
        <section className="inset stack" key={item.line.id}>
          <small>{item.title}</small>
          {item.parts.length > 1 && (
            <p>
              {canDivide(item.line, item.parts)
                ? 'Choosing multiple sentences splits this beat at the sentence boundaries, preserving the total duration.'
                : 'Select one reading. The beat needs its original timing or production details.'}
            </p>
          )}
          {item.parts.map((part, i) => (
            <div className="stack" key={i}>
              <strong>{part.passage}</strong>
              {!part.proposals.length && (
                <p className="warn">No claim · {Array.from(new Set(part.reasons)).join(' · ')}</p>
              )}
              {part.proposals.map((r) => (
                <div key={r.witness}>
                  <button
                    className="pick"
                    aria-pressed={item.choices.get(i) === r}
                    onClick={() => toggle(item, i, r)}
                  >
                    {r.subject} → {r.predicate} → {r.target}
                    <span>{item.choices.get(i) === r ? 'Selected' : 'Select reading'}</span>
                  </button>
                  <GrammarSource g={r} />
                </div>
              ))}
            </div>
          ))}
        </section>
      ))}
      {items.length > 0 && (
        <button
          className="btn primary"
          disabled={busy || !count}
          onClick={() => {
            try {
              commit(applyReadings(cut, new Map(selected.map((x) => [x.line.id, x]))))
            } catch (e) {
              fail(String(e))
            }
          }}
        >
          Link selected claims · {count}
        </button>
      )}
    </div>
  )
}
