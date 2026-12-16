import { useEffect, useState } from 'react'
import { GitBranch, LibraryBig, ScrollText } from 'lucide-react'
import {
  editionGraph,
  exchange,
  languagesFor,
  languageNames,
  type GraphResult,
  type EditionGraph,
  type RowRef,
} from './edition'
import type { Story } from './story'
import { download } from './tools'
import { Evidence } from './Evidence'
import { RecordedAccess } from './RecordedAccess'
import { RecordedReadings } from './RecordedReadings'
import { Stored } from './Stored'
import { LanguageOptions } from './Choices'

type Props = { story: Story; select: (beat: string) => void; change: (l: Story['languages']) => void }
type View = { graph: EditionGraph; result: GraphResult }
export function Timeline({ story, select, change }: Props) {
  const [data, set] = useState<View>()
  const [cutIndex, cut] = useState(story.cuts.findIndex((c) => c.id === story.active))
  const [thread, choose] = useState(-1)
  const [notice, tell] = useState('')
  const [busy, wait] = useState('')
  const [code, identify] = useState('')
  const [name, label] = useState('')
  const [tab, show] = useState(
    story.cuts[cutIndex].facts.some((f) => f.citation) ? 'Sources' : 'Conversations',
  )
  const [confirm, approve] = useState('')
  useEffect(() => {
    let live = true
    set(undefined)
    tell('')
    approve('')
    languagesFor(story)
      .then((iso) => editionGraph(story, iso))
      .then(async (graph) => {
        const result = await exchange(graph, 'inspect')
        if (live) set({ result, graph })
      })
      .catch((e) => {
        if (live) tell(e.message)
      })
    return () => {
      live = false
    }
  }, [story])
  if (!data) return <p role="status">{notice || 'Resolving language names and composing all cuts…'}</p>
  const { graph, result } = data
  const { ids, editions, verified, records } = result
  const current = graph.cuts[cutIndex]
  const root = ids[graph.root]
  const receipt = editions.find((e) => e.root === root)
  const actor = current.threads[thread]
  const registered = story.languages ?? []
  const run = async (action: 'record' | 'forget', witness?: string) => {
    approve('')
    tell('')
    wait(
      action === 'record'
        ? 'Recording the edition and checking its paths…'
        : 'Retracting the selected witness…',
    )
    try {
      const next = await exchange(graph, action, root, witness)
      set({ graph, result: next })
      const status =
        action === 'forget'
          ? 'Witness removed. The draft is unchanged.'
          : next.verified
            ? 'Edition verified against Laplace.'
            : 'The witness exists but the stored paths or claims differ. Inspect before use.'
      tell(next.warning ? next.warning + ' Readback found the following. ' + status : status)
    } catch (e) {
      tell(String(e))
    } finally {
      wait('')
    }
  }
  const line = (r: RowRef) => {
    const entry = r.account === undefined ? undefined : records.find((x) => x.claim === ids[r.account!])
    return (
      <details className="pathRow" key={r.beat.id}>
        <summary>
          <strong>{r.person}</strong> · {r.beat.text || r.beat.kind}
        </summary>
        <p>
          {[r.beat.route, r.beat.language].filter(Boolean).join(' · ')}{' '}
          {r.pending ? '· Held for review · ' + r.pending : entry ? '· Attributed account verified' : ''}
        </p>
        <small>Occurrence</small>
        <code>{ids[r.index]}</code>
        {r.words !== undefined && (
          <>
            <small>Words</small>
            <code>{ids[r.words]}</code>
          </>
        )}
        {r.persona !== undefined && (
          <>
            <small>Persona</small>
            <code>{ids[r.persona]}</code>
          </>
        )}
        {r.prior !== undefined && (
          <>
            <small>Cites earlier occurrence</small>
            <code>{ids[r.prior]}</code>
          </>
        )}
        {entry && (
          <>
            <small>Record holding the account</small>
            <code>{entry.context}</code>
          </>
        )}
        <p>
          Included in{' '}
          {current.threads
            .filter((t) => t.rows.includes(r))
            .map((t) => t.name)
            .join(', ') || 'director timeline only'}
        </p>
        {current.id === story.active && (
          <button className="link" onClick={() => select(r.beat.id)}>
            Go to beat
          </button>
        )}
      </details>
    )
  }
  return (
    <div className="stack timeline">
      <div className="row between">
        <strong>{story.title}</strong>
        <span className={verified ? 'yes' : 'stamp'}>
          {verified ? 'Verified in Laplace' : receipt ? 'Readback incomplete' : 'Draft · composed'}
        </span>
      </div>
      <div className="wrap">
        {['Conversations', 'Scenes', 'Story time', 'Sources', 'Languages', 'Editions'].map((t) => (
          <button
            className="chip"
            key={t}
            aria-pressed={tab === t}
            onClick={() => {
              show(t)
              approve('')
            }}
          >
            {t}
          </button>
        ))}
      </div>
      {notice && <p role="status">{notice}</p>}
      {busy && <p role="status">{busy}</p>}
      {tab === 'Sources' && (
        <>
          <label>
            Cut
            <select
              value={cutIndex}
              onChange={(e) => {
                cut(+e.target.value)
                choose(-1)
              }}
            >
              {graph.cuts.map((c, i) => (
                <option key={c.id} value={i}>
                  {c.name}
                </option>
              ))}
            </select>
          </label>
          <Evidence
            key={current.id}
            cut={current}
            graph={graph}
            result={result}
            select={current.id === story.active ? select : undefined}
          />
        </>
      )}
      {(tab === 'Conversations' || tab === 'Scenes' || tab === 'Story time') && (
        <>
          <div className="grid2">
            <label>
              Cut
              <select
                value={cutIndex}
                onChange={(e) => {
                  cut(+e.target.value)
                  choose(-1)
                }}
              >
                {graph.cuts.map((c, i) => (
                  <option key={c.id} value={i}>
                    {c.name}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Trace participation
              <select value={thread} onChange={(e) => choose(+e.target.value)}>
                <option value={-1}>Entire cast</option>
                {current.threads.map((a, i) => (
                  <option key={i} value={i}>
                    {a.name}
                  </option>
                ))}
              </select>
            </label>
          </div>
          <div className="inset">
            <small>
              {actor
                ? actor.name + ' · history'
                : tab === 'Story time'
                  ? 'Chronological history'
                  : tab === 'Scenes'
                    ? 'Ordered scenes'
                    : 'All conversations'}
            </small>
            <code>
              {
                ids[
                  actor?.index ??
                    (tab === 'Story time'
                      ? (current.storyOrder ?? current.timeline)
                      : tab === 'Scenes'
                        ? current.timeline
                        : current.dialogue)
                ]
              }
            </code>
            {actor && (
              <>
                <small>Performer and personas</small>
                <code>{ids[actor.profile]}</code>
              </>
            )}
            <p>
              Director view. Participation follows the signals available to each character. A shared
              conversation can include words they did not understand. Start another conversation from
              Direction.
            </p>
          </div>
          {tab === 'Story time' && (
            <p>
              {current.storyOrder === undefined
                ? 'No story years set. Memory follows script order.'
                : 'Scenes follow story year. Undated scenes stay isolated. Numbers show script position.'}
            </p>
          )}
          {(tab === 'Story time'
            ? current.chronologicalScenes
            : tab === 'Scenes'
              ? current.scenes
              : (actor?.conversations ?? current.conversations)
          ).map((c, i) => {
            const visible = actor ? c.rows.filter((r) => actor.rows.includes(r)) : c.rows
            if (!visible.length) return null
            return (
              <section key={i} className="inset">
                <div className="row between">
                  <strong>
                    {tab === 'Story time'
                      ? (current.chronologicalScenes[i].year ?? 'Undated') +
                        ' · Scene ' +
                        current.chronologicalScenes[i].script
                      : i + 1}{' '}
                    · {c.title}
                  </strong>
                  <span>{visible.length} beats</span>
                </div>
                <code>{ids[c.index]}</code>
                {visible.map(line)}
              </section>
            )
          })}
          {tab === 'Conversations' && !(actor?.conversations ?? current.conversations).length && (
            <p>No dialogue in this selection.</p>
          )}
        </>
      )}
      {tab === 'Languages' && (
        <>
          <p>
            Each identifier names a language. New mappings are attributed to this edition when recorded. You
            can use the names in cast profiles and dialogue.
          </p>
          {languageNames(story).map((n) => {
            const l = registered.find((l) => l.name === n)
            const codes = graph.iso[n] ?? []
            return (
              <div className="row between inset" key={n}>
                <strong>{n}</strong>
                <span>
                  {l
                    ? l.code + ' · Author'
                    : codes.length
                      ? codes.join(', ') + ' · ISO 639'
                      : 'No exact ISO name'}
                </span>
                {l ? (
                  <button className="link" onClick={() => change(registered.filter((x) => x !== l))}>
                    Remove mapping
                  </button>
                ) : (
                  <button className="link" onClick={() => label(n)}>
                    Set identifier
                  </button>
                )}
              </div>
            )
          })}
          <form
            className="stack"
            onSubmit={(e) => {
              e.preventDefault()
              if (!code.trim() || !name.trim()) return
              change([
                ...registered.filter((l) => l.name !== name.trim()),
                { code: code.trim(), name: name.trim() },
              ])
              label('')
              identify('')
            }}
          >
            <div className="grid2">
              <label>
                Language name
                <input
                  required
                  list="storyLanguages"
                  maxLength={512}
                  value={name}
                  onChange={(e) => label(e.target.value)}
                />
                <LanguageOptions query={name} id="storyLanguages" extra={languageNames(story)} />
              </label>
              <label>
                Identifier
                <input required maxLength={128} value={code} onChange={(e) => identify(e.target.value)} />
              </label>
            </div>
            <button className="btn" disabled={!name.trim() || !code.trim()}>
              Save language
            </button>
          </form>
        </>
      )}
      {tab === 'Editions' && (
        <>
          <div className="inset">
            <small>Whole project · {graph.cuts.length} cuts</small>
            <code>{root}</code>
            {graph.cuts.map((c) => (
              <div key={c.id}>
                <p>{c.name}</p>
                <code>{ids[c.index]}</code>
              </div>
            ))}
          </div>
          <p>
            Recording sends all cuts, private notes, lore and identities to the shared dev substrate. Anyone
            with database access may be able to read them. The edition asserts membership,{' '}
            {graph.request.accounts.length} attributed accounts and {graph.request.languages.length} author
            language mappings. Earlier editions persist until you forget them.
          </p>
          {graph.cuts.some((c) => c.rows.some((r) => r.pending)) && (
            <div className="inset">
              <small>Held for review</small>
              <p>
                These lines remain in the manuscript. Their linked accounts will not be attested in this
                edition.
              </p>
              {graph.cuts.map((c) =>
                c.rows
                  .filter((r) => r.pending)
                  .map((r) => (
                    <button
                      key={c.id + r.beat.id}
                      className="pick"
                      disabled={c.id !== story.active}
                      onClick={() => select(r.beat.id)}
                    >
                      {c.name} · {r.scene} · {r.person}
                      <span>
                        {r.pending} {r.beat.text}
                      </span>
                    </button>
                  )),
              )}
            </div>
          )}
          {!receipt && (
            <button className="btn primary" disabled={!!busy} onClick={() => run('record')}>
              <LibraryBig />
              Record edition in Laplace
            </button>
          )}
          <button
            className="btn"
            onClick={() =>
              download(
                story.title + '.provenance.json',
                JSON.stringify({ graph: graph.request, ...result }, null, 2),
                'application/json',
              )
            }
          >
            <ScrollText />
            Export private graph and evidence
          </button>
          {editions.map((e) => (
            <div key={e.witness} className="inset">
              <small>{e === receipt ? 'Current edition' : 'Other edition'}</small>
              <code>{e.root}</code>
              <small>Witness · trust {e.trust}</small>
              <code>{e.witness}</code>
              <small>Lineage</small>
              <code>{e.lineage}</code>
              {e === receipt && <p>{records.length} testimony records returned</p>}
              <Stored project={story.id} witness={e.witness} />
              <RecordedAccess key={'access' + e.witness} project={story.id} witness={e.witness} />
              <RecordedReadings key={e.witness} project={story.id} witness={e.witness} />
              {confirm === e.witness ? (
                <div className="wrap">
                  <button disabled={!!busy} className="btn" onClick={() => run('forget', e.witness)}>
                    Confirm forget
                  </button>
                  <button className="link" onClick={() => approve('')}>
                    Cancel
                  </button>
                </div>
              ) : (
                <button className="link" disabled={!!busy} onClick={() => approve(e.witness)}>
                  Forget this witness
                </button>
              )}
            </div>
          ))}
        </>
      )}
      {tab !== 'Editions' && (
        <button className="btn" onClick={() => show('Editions')}>
          <GitBranch />
          View editions and witnesses
        </button>
      )}
    </div>
  )
}
