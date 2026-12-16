import { useState } from 'react'
import { label, sourceUrl } from './story'
import type { EditionGraph, GraphResult } from './edition'
import { download } from './tools'

type CutGraph = EditionGraph['cuts'][number]
type Props = { cut: CutGraph; graph: EditionGraph; result: GraphResult; select?: (id: string) => void }

// Show occurrences next to one another only when their exact endpoint
// handles coincide. A reference to the same noun never transfers truth.
export function Evidence({ cut, graph, result, select }: Props) {
  const [query, search] = useState('')
  const [focus, follow] = useState('')
  const [kind, filter] = useState('')
  const [doc, choose] = useState('')
  const { ids } = result
  const documents = new Map<string, string>()
  const endpoints = new Map<string, string>()
  const occurrences = new Map<string, CutGraph['rows']>()
  for (const row of cut.rows) {
    if (!row.beat.fact) continue
    const rows = occurrences.get(row.beat.fact)
    if (rows) rows.push(row)
    else occurrences.set(row.beat.fact, [row])
  }
  const recorded = new Set(result.records.map((r) => r.claim))
  const entries = cut.evidence.map(({ f, document, reference, relation }) => {
    const source = document === undefined ? '' : ids[document]
    if (source && (f.source || f.citation?.url)) documents.set(source, f.source || f.citation!.url)
    const components = graph.request.nodes[relation]
    const pair =
      Array.isArray(components) && components.length === 3 ? [ids[components[0]], ids[components[2]]] : []
    if (pair.length) {
      endpoints.set(pair[0], f.subject)
      endpoints.set(pair[1], f.target)
    }
    const rows = occurrences.get(f.id) ?? []
    return {
      f,
      source,
      pair,
      rows,
      claim: ids[relation],
      location: reference === undefined ? '' : ids[reference],
      type: f.citation?.kind ?? 'World book',
    }
  })
  const visible = entries.filter(
    ({ f, pair, source, type, rows }) =>
      (!focus || pair.includes(focus)) &&
      (!kind || kind === type) &&
      (!doc || doc === source) &&
      [
        label(f),
        f.source,
        f.question,
        f.citation?.locator,
        f.citation?.excerpt,
        ...rows.map((r) => r.beat.text),
      ].some((t) => t?.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase())),
  )
  const clear = () => {
    search('')
    filter('')
    choose('')
    follow('')
  }
  const details = () =>
    download(
      'source-notes.txt',
      [
        cut.name,
        'Editorial references · ' +
          (result.verified ? 'Edition paths verified' : 'Draft') +
          ' · ' +
          ids[graph.root],
        ...visible.map(({ f, type, rows, claim, location }) =>
          [
            type + ' · ' + f.truth + ' · ' + label(f),
            f.source,
            f.citation?.locator,
            f.citation?.url,
            f.citation?.excerpt && '“' + f.citation.excerpt + '”',
            ...rows.map((r) => r.scene + ' · ' + (r.pending || r.beat.mode) + ' · ' + r.beat.text),
            'Relation ' + claim,
            location && 'Citation ' + location,
          ]
            .filter(Boolean)
            .join('\n'),
        ),
      ].join('\n\n'),
    )
  return (
    <section className="stack sources">
      <h3>Source notes</h3>
      <p>
        Select a name or object to see entries with the same Laplace handle. The writer supplies the links.
        Verification checks the stored edition. Sources still need independent review.
      </p>
      <input
        aria-label="Search source notes"
        placeholder="Search names, passages and notes"
        value={query}
        onChange={(e) => search(e.target.value)}
      />
      <div className="grid2">
        <label>
          Document
          <select value={doc} onChange={(e) => choose(e.target.value)}>
            <option value="">All documents</option>
            {[...documents].map(([id, title]) => (
              <option key={id} value={id}>
                {title}
              </option>
            ))}
          </select>
        </label>
        <label>
          Show entries
          <select value={kind} onChange={(e) => filter(e.target.value)}>
            <option value="">All types</option>
            {[...new Set(entries.map((x) => x.type))].map((t) => (
              <option key={t}>{t}</option>
            ))}
          </select>
        </label>
      </div>
      <div className="wrap">
        <span className="stamp">
          {visible.length} of {entries.length} entries
        </span>
        {focus && <span>Following {endpoints.get(focus)}</span>}
        <button className="link" onClick={clear}>
          Clear filters
        </button>
        <button className="link" disabled={!visible.length} onClick={details}>
          Download notes
        </button>
      </div>
      {focus && <code>{focus}</code>}
      {!visible.length && (
        <p>{entries.length ? 'No matching entries.' : 'Add an entry and citation in the world book.'}</p>
      )}
      {visible.map(({ f, type, pair, rows, claim, location }) => (
        <article key={f.id} className="pathRow stack">
          <div className="row between">
            <strong>{type}</strong>
            <span className={f.truth === 'Open' ? 'warn' : 'stamp'}>
              {f.truth === 'Open'
                ? 'Open'
                : f.truth === 'False'
                  ? 'Author · Refuted'
                  : 'Author · Established'}
            </span>
          </div>
          <div className="wrap">
            {f.truth === 'False' && <strong className="warn">Refuted claim</strong>}
            {pair.length ? (
              <>
                <button
                  className="chip"
                  aria-pressed={focus === pair[0]}
                  onClick={() => {
                    clear()
                    follow(pair[0])
                  }}
                >
                  {f.subject}
                </button>
                {f.predicate}
                <button
                  className="chip"
                  aria-pressed={focus === pair[1]}
                  onClick={() => {
                    clear()
                    follow(pair[1])
                  }}
                >
                  {f.target}
                </button>
              </>
            ) : (
              label(f)
            )}
          </div>
          {f.citation?.excerpt && <q>{f.citation.excerpt}</q>}
          <div>
            {f.citation?.url && sourceUrl(f.citation.url) ? (
              <a className="link" href={f.citation.url} target="_blank" rel="noreferrer">
                {f.source || 'Open document'} ↗
              </a>
            ) : (
              f.source
            )}
            {f.citation?.locator && <small> · {f.citation.locator}</small>}
          </div>
          {rows.map((r) => (
            <div key={r.index}>
              <p>{r.beat.text}</p>
              <small>
                {r.scene} · {r.pending ? 'Held for review · ' + r.pending : r.beat.mode}
              </small>
              {select && (
                <button className="link" onClick={() => select(r.beat.id)}>
                  Go to beat
                </button>
              )}
            </div>
          ))}
          {!rows.length && <small>No linked beat in this cut</small>}
          <details>
            <summary>Laplace handles</summary>
            <small>Relation</small>
            <code>{claim}</code>
            {location && (
              <>
                <small>Citation</small>
                <code>{location}</code>
              </>
            )}
            {rows.map((r) => (
              <div key={r.index}>
                <small>
                  {r.account === undefined
                    ? 'Occurrence'
                    : recorded.has(ids[r.account])
                      ? 'Recorded account'
                      : 'Draft account'}
                </small>
                <code>{ids[r.index]}</code>
              </div>
            ))}
          </details>
        </article>
      ))}
    </section>
  )
}
