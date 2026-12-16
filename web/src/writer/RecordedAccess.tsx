import { useState } from 'react'
import { writerRequest } from '@writer-host'

type Entry = {
  cut: string
  scene: string
  beat: number
  occurrence: string
  person: string
  reader: string
  age: number | null
  medium: string | null
  reception: string
  words: string | null
  mode: string | null
  relation: string | null
  lifeStage: string | null
}

export function RecordedAccess({ project, witness }: { project: string; witness: string }) {
  const [rows, load] = useState<Entry[]>()
  const [who, select] = useState('')
  const [cut, choose] = useState('')
  const [busy, mark] = useState(false)
  const [error, fail] = useState('')
  async function read() {
    mark(true)
    fail('')
    try {
      const result = await writerRequest<Entry[]>('/perceptions/' + project + '/' + witness)
      load(result)
      choose(result[0]?.cut ?? '')
      select(result[0]?.person ?? '')
    } catch (e) {
      fail(String(e))
    } finally {
      mark(false)
    }
  }
  const scenes = rows?.filter((x) => x.cut === cut) ?? []
  const people = new Map(scenes.map((r) => [r.person, r.reader]))
  return (
    <div className="stack">
      {rows ? (
        <>
          <div className="row between">
            <strong>Experience in story time</strong>
            <button className="link" onClick={() => load(undefined)}>
              Hide experience
            </button>
          </div>
          {!rows.length ? (
            <p>No participants in this edition.</p>
          ) : (
            <>
              <p>
                Choose a performer to trace which lines reached them and what they could understand at the
                time. Open an event to inspect its recorded evidence.
              </p>
              <div className="wrap">
                <label>
                  Recorded cut
                  <select
                    value={cut}
                    onChange={(e) => {
                      const next = e.target.value
                      const cast = rows.filter((x) => x.cut === next)
                      choose(next)
                      select(cast.find((x) => x.person === who)?.person ?? cast[0].person)
                    }}
                  >
                    {Array.from(new Set(rows.map((r) => r.cut))).map((c) => (
                      <option key={c}>{c}</option>
                    ))}
                  </select>
                </label>
                <label>
                  Recorded performer
                  <select value={who} onChange={(e) => select(e.target.value)}>
                    {Array.from(people, ([id, name]) => (
                      <option key={id} value={id}>
                        {name}
                      </option>
                    ))}
                  </select>
                </label>
              </div>
              {scenes
                .filter((r) => r.person === who)
                .map((r, i) => (
                  <details className="pathRow" key={r.occurrence + who + i}>
                    <summary>
                      <small>
                        {r.scene} · beat {r.beat}
                        {r.age !== null ? ' · age ' + r.age : ''}
                      </small>
                      <strong>
                        {r.medium ?? 'Unknown medium'} · {r.reception}
                      </strong>
                    </summary>
                    {r.words && <p>{r.words}</p>}
                    {r.relation && (
                      <>
                        <small>{r.mode} · linked statement</small>
                        <code>{r.relation}</code>
                      </>
                    )}
                    <small>Occurrence</small>
                    <code>{r.occurrence}</code>
                    <small>Performer</small>
                    <code>{r.person}</code>
                    {r.lifeStage && (
                      <>
                        <small>Life stage</small>
                        <code>{r.lifeStage}</code>
                      </>
                    )}
                  </details>
                ))}
            </>
          )}
        </>
      ) : (
        <button className="btn" disabled={busy} onClick={read}>
          {busy ? 'Tracing access…' : 'Trace experience in Laplace'}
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
