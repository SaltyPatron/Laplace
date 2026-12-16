import { useState } from 'react'
import { writerRequest } from '@writer-host'
import { download } from './tools'
type Exchange = {
  cut: string
  id: string
  lines: {
    id: string
    text: string
    speaker: string | null
    language: string | null
    account: string | null
    source: string | null
    context: string | null
  }[]
}
export function Stored({ project, witness }: { project: string; witness: string }) {
  const [lines, load] = useState<Exchange[]>()
  const [status, show] = useState('')
  const [filter, find] = useState('')
  async function read() {
    show('Reading from Laplace…')
    try {
      const result = await writerRequest<Exchange[]>('/conversations/' + project + '/' + witness)
      load(result)
      show(result.length ? '' : 'This edition contains no dialogue.')
    } catch (e) {
      show(String(e))
    }
  }
  return (
    <div className="stack">
      {lines?.length ? (
        <>
          <div className="row between">
            <strong>Recorded conversation history</strong>
            <button className="link" onClick={() => load(undefined)}>
              Hide history
            </button>
          </div>
          <label>
            Search recorded dialogue
            <input value={filter} onChange={(e) => find(e.target.value)} />
          </label>
          <button
            className="link"
            onClick={() =>
              download('Dialogue-' + witness + '.json', JSON.stringify(lines, null, 2), 'application/json')
            }
          >
            Download recorded dialogue
          </button>
          {lines.map((c, i) => {
            const rows = c.lines.filter((l) =>
              [l.speaker, l.text, l.language, l.id].some((v) =>
                v?.toLocaleLowerCase().includes(filter.toLocaleLowerCase()),
              ),
            )
            if (!rows.length) return null
            return (
              <div className="inset" key={i}>
                <small>{c.cut}</small>
                <code>{c.id}</code>
                {rows.map((l, j) => (
                  <details key={j} className="pathRow">
                    <summary>
                      <strong>{l.speaker ?? 'No speaker'}</strong> · {l.text}
                    </summary>
                    <p>
                      {l.language} {l.account}
                    </p>
                    <code>{l.id}</code>
                    {l.source && (
                      <>
                        <small>Cites</small>
                        <code>{l.source}</code>
                      </>
                    )}
                    {l.context && (
                      <>
                        <small>Attested in</small>
                        <code>{l.context}</code>
                      </>
                    )}
                  </details>
                ))}
              </div>
            )
          })}
        </>
      ) : (
        <button className="btn" onClick={read}>
          Read dialogue from Laplace
        </button>
      )}
      {status && <p>{status}</p>}
    </div>
  )
}
