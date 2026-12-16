import { useEffect, useState } from 'react'
import { writerRequest } from '@writer-host'
import type { Beat } from './story'

type Choice = { id: string; label: string; parts: string[]; detail: string }
const kinds = {
  sense: 'Sense',
  upos: 'Part of speech',
  deprel: 'Dependency relation',
  vnrole: 'Thematic role',
  lexfile: 'Lexicographer file',
  fnframe: 'FrameNet frame',
}
export type Reading = Choice & { kind: keyof typeof kinds; term: string }

function useChoices(list: string, q: string) {
  const [items, load] = useState<Choice[]>([])
  const [message, notify] = useState('')
  useEffect(() => {
    load([])
    notify('')
    if ((list === 'language' || list === 'sense') && !q.trim()) return
    const ac = new AbortController()
    const id = setTimeout(() => {
      notify('Looking up…')
      writerRequest<Choice[]>('/choices/' + list + '?q=' + encodeURIComponent(q.trim()), {
        signal: ac.signal,
      })
        .then((rows) => {
          if (!ac.signal.aborted) {
            load(rows)
            notify(rows.length ? '' : 'No matches')
          }
        })
        .catch((e) => {
          if (!ac.signal.aborted) notify(e.message)
        })
    }, 240)
    return () => {
      clearTimeout(id)
      ac.abort()
    }
  }, [q, list])
  return { items, message }
}

export function LanguageOptions({ id, query, extra }: { id: string; query: string; extra: string[] }) {
  const { items, message } = useChoices('language', query)
  return (
    <>
      <datalist id={id}>
        {[...new Set([...extra, ...items.map((x) => x.label)])].map((l) => (
          <option key={l} value={l}>
            {items.find((i) => i.label === l)?.detail || 'Project'}
          </option>
        ))}
      </datalist>
      {message && message !== 'Looking up…' && message !== 'No matches' && (
        <span className="warn">{message}</span>
      )}
    </>
  )
}
export function Readings({ beat, edit }: { beat: Beat; edit: (delta: Partial<Beat>) => void }) {
  const [kind, choose] = useState<keyof typeof kinds>('sense')
  const [term, type] = useState('')
  const [prefix, search] = useState('')
  const [opened, open] = useState(false)
  const { items, message } = useChoices(
    opened ? kind : 'sense',
    !opened ? '' : kind === 'sense' ? term : prefix,
  )
  const readings = beat.readings ?? []
  return (
    <details className="readings" onToggle={(e) => open(e.currentTarget.open)}>
      <summary>Language & meaning · {readings.length}</summary>
      <div className="stack">
        <p>Choose a reading for this beat. Selections are author annotations.</p>
        <label>
          Word or phrase in this beat
          <input value={term} maxLength={512} onChange={(e) => type(e.target.value)} />
        </label>
        <label>
          Lookup
          <select
            value={kind}
            onChange={(e) => {
              choose(e.target.value as keyof typeof kinds)
              search('')
            }}
          >
            {Object.entries(kinds).map(([id, name]) => (
              <option value={id} key={id}>
                {name}
              </option>
            ))}
          </select>
        </label>
        {kind !== 'sense' && (
          <label>
            Filter options
            <input maxLength={128} value={prefix} onChange={(e) => search(e.target.value)} />
          </label>
        )}
        {term && !beat.text.includes(term) && <p className="warn">The phrase must match the line exactly.</p>}
        {message && <p>{message}</p>}
        <div className="choiceList">
          {items.map((x) => (
            <button
              className="pick"
              disabled={
                !term.trim() ||
                !beat.text.includes(term) ||
                readings.some((v) => v.id === x.id && v.kind === kind && v.term === term)
              }
              key={x.id}
              onClick={() => edit({ readings: [...readings, { ...x, term, kind }] })}
            >
              {x.label}
              {kind === 'sense' && <span>{x.detail}</span>}
            </button>
          ))}
        </div>
        {readings.map((x, i) => (
          <div className="inset" key={i}>
            <small>
              {kinds[x.kind]} · {x.term}
            </small>
            <strong>{x.label}</strong>
            <code>{x.id}</code>
            {!beat.text.includes(x.term) && (
              <span className="warn">Phrase changed · review this annotation</span>
            )}
            <button className="link" onClick={() => edit({ readings: readings.filter((_, j) => j !== i) })}>
              Remove annotation
            </button>
          </div>
        ))}
      </div>
    </details>
  )
}
