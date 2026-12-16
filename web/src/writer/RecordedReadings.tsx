import { useState } from 'react'
import { writerRequest } from '@writer-host'

type Row = {
  cut: string
  scene: string
  beat: number
  account: string
  person: string
  reader: string
  slot: number
  mark: string
  term: string | null
  example: string | null
  lesson: string | null
  disputed: boolean
  resolved: string | null
}
function groups(rows: Row[]) {
  const list = new Map<string, Row[]>()
  for (const row of rows) {
    const key = JSON.stringify([row.cut, row.scene, row.beat, row.account, row.person])
    const found = list.get(key)
    if (found) found.push(row)
    else list.set(key, [row])
  }
  return Array.from(list.values())
}
export function RecordedReadings({ project, witness }: { project: string; witness: string }) {
  const [rows, load] = useState<Row[]>()
  const [busy, mark] = useState(false)
  const [error, fail] = useState('')
  async function read() {
    mark(true)
    fail('')
    try {
      load(await writerRequest<Row[]>('/readings/' + project + '/' + witness))
    } catch (e) {
      fail(String(e))
    } finally {
      mark(false)
    }
  }
  return (
    <div className="stack">
      {rows ? (
        <>
          <div className="row between">
            <strong>Readings from the recorded edition</strong>
            <button className="link" onClick={() => load(undefined)}>
              Hide readings
            </button>
          </div>
          <p>
            Laplace follows each reader’s earlier encounters in story time. Open a reading to see the source
            accounts for each sign.
          </p>
          {!rows.length && <p>No witnessed coded messages in this edition.</p>}
          {groups(rows).map((items, i) => {
            const r = items[0]
            const outcome = r.resolved
              ? items
                  .filter((row, k) => !k || items[k - 1].slot !== row.slot)
                  .map((row) => row.term)
                  .join(' ')
              : items.some((x) => x.disputed)
                ? 'Conflicting evidence'
                : 'Incomplete evidence'
            return (
              <details className="pathRow" key={i}>
                <summary>
                  <small>
                    {r.cut} · {r.scene} · beat {r.beat}
                  </small>
                  <strong>
                    {r.reader} · {outcome}
                  </strong>
                </summary>
                <small>Recorded account</small>
                <code>{r.account}</code>
                {r.resolved && (
                  <>
                    <small>Inferred relation</small>
                    <code>{r.resolved}</code>
                  </>
                )}
                {items.map((x, j) => (
                  <div className="inset" key={j}>
                    <strong>
                      {x.mark} → {x.term ?? 'No witnessed match'}
                    </strong>
                    {x.disputed && <p className="warn">Multiple meanings</p>}
                    {x.example && (
                      <>
                        <small>Example</small>
                        <code>{x.example}</code>
                        <small>Lesson</small>
                        <code>{x.lesson}</code>
                      </>
                    )}
                  </div>
                ))}
              </details>
            )
          })}
        </>
      ) : (
        <button className="btn" disabled={busy} onClick={read}>
          {busy ? 'Reading stored evidence…' : 'Read signs from Laplace'}
        </button>
      )}
      {error && (
        <p role="alert" className="warn">
          {error}
        </p>
      )}
    </div>
  )
}
