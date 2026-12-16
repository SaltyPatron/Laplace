import { ageAt, historyAt, delivery, encoded, methods, routes } from './perspective'
import { GrammarSource } from './ClaimReview'
import { available } from './predications'
import { SignalEditor, SignalProof } from './SignalPanel'
import { useEffect, useState } from 'react'
import { Check, Ear, EyeOff, GitBranch, Globe2, ScanLine, Sparkles, Undo2 } from 'lucide-react'
import { writerRequest } from '@writer-host'
import { beat, kinds, label, type Beat, type Cut, type Moment, type Match } from './story'
import { LanguageOptions, Readings } from './Choices'
import { People, Portrait } from './tools'

type Props = {
  languages: string[]
  m: Moment
  cut: Cut
  all: Moment[]
  edit: (b: Partial<Beat>) => void
  insert: (b: Beat, fork?: string) => void
  findClaims: () => void
  world: () => void
  talk: (id: string) => void
}
export function Inspector(p: Props) {
  const [tab, set] = useState('Direction')
  return (
    <div className="inspector">
      <nav className="tabs">
        {['Direction', 'Evidence', 'Laplace'].map((t) => (
          <button key={t} aria-pressed={tab === t} onClick={() => set(t)}>
            {t === 'Laplace' && <Sparkles />}
            {t}
          </button>
        ))}
      </nav>
      <div className="insBody" key={p.m.beat.id + tab}>
        {tab === 'Direction' ? (
          <Direction {...p} />
        ) : tab === 'Evidence' ? (
          <Evidence {...p} />
        ) : (
          <Research {...p} />
        )}
      </div>
    </div>
  )
}
function Direction({ m, cut, edit, all, world, talk, languages }: Props) {
  const b = m.beat
  const speaker = cut.cast.find((c) => c.id === b.actor)
  const langs = Array.from(
    new Set([...languages, ...cut.cast.flatMap((c) => c.languages), b.language]),
  ).filter(Boolean)
  const room = cut.cast.filter((a) => m.scene.cast.includes(a.id))
  const sources = historyAt(all, m)
    .filter((x) => x !== m)
    .filter((x) => !x.pending && x.linked?.id === b.fact && x.views.get(b.actor)?.understands)
  return (
    <>
      <div className="row between">
        <small>Selected beat</small> <span className="stamp">{b.seconds}s</span>
      </div>
      <div className="grid2">
        <label>
          Type
          <select
            disabled={!!b.check || !!b.signal}
            value={b.kind}
            onChange={(e) => {
              const kind = e.target.value as Beat['kind']
              const a = speaker ?? room[0]
              edit({
                kind,
                route: undefined,
                actor: ['Dialogue', 'Lyric', 'Thought', 'Improv', 'Disguise'].includes(kind)
                  ? (a?.id ?? '')
                  : '',
                language: kind === 'Dialogue' || kind === 'Lyric' ? (a?.languages[0] ?? '') : '',
                mode: kind === 'Dialogue' || kind === 'Lyric' ? 'Says' : 'Shows',
                subtitle: '',
                listeners: kind === 'Disguise' ? [] : null,
                from: '',
                requires: '',
                fact: '',
                reviewLink: false,
                newConversation: false,
              })
            }}
          >
            {kinds.map((k) => (
              <option key={k}>{k}</option>
            ))}
          </select>
        </label>
        <label>
          Performer
          <select
            disabled={!!b.check || !!b.signal}
            value={b.actor}
            onChange={(e) => edit({ actor: e.target.value, from: '' })}
          >
            <option value="">None</option>
            {cut.cast.map((a) => (
              <option key={a.id} value={a.id}>
                {a.name}
              </option>
            ))}
          </select>
        </label>
      </div>
      {b.kind !== 'Note' && b.kind !== 'Thought' && !b.check && (
        <label>
          Delivery
          <select
            value={b.route ?? ''}
            onChange={(e) => {
              const route = (e.target.value || undefined) as Beat['route']
              const symbolic = encoded(delivery({ ...b, route }))
              edit({ route, ...(symbolic ? {} : { language: '', subtitle: '' }) })
            }}
          >
            <option value="">Default · {delivery({ ...b, route: undefined })}</option>
            {(b.signal
              ? ['Physical contact', 'Visual event', 'Sound']
              : b.kind === 'Dialogue' || b.kind === 'Lyric'
                ? methods
                : routes
            ).map((x) => (
              <option key={x}>{x}</option>
            ))}
          </select>
        </label>
      )}
      {encoded(delivery(b)) && (
        <>
          {b.kind === 'Dialogue' && (
            <button
              className="link"
              aria-pressed={!!b.newConversation}
              onClick={() => edit({ newConversation: !b.newConversation })}
            >
              {b.newConversation ? 'Join previous conversation' : 'Start a new conversation'}
            </button>
          )}
          <label>
            Language
            <input
              list="languages"
              value={b.language}
              placeholder="Everyone understands"
              onChange={(e) => edit({ language: e.target.value })}
            />
            <LanguageOptions id="languages" query={b.language} extra={langs} />
          </label>
          <label>
            Audience subtitle
            <textarea
              rows={2}
              placeholder="Optional translation"
              value={b.subtitle}
              onChange={(e) => edit({ subtitle: e.target.value })}
            />
          </label>
        </>
      )}
      <SignalEditor m={m} all={all} edit={edit} />
      <Readings beat={b} edit={edit} />
      {b.kind === 'Disguise' && (
        <p>
          The line sets the public name until the next change. Skills and memories stay with the performer.
        </p>
      )}
      {b.check && (
        <div className="inset">
          <small>Original d20 record</small>
          <strong>
            {b.check.title} · {b.check.person}
          </strong>
          <p>{b.check.when}</p>
          <p>Success · {b.check.success}</p>
          <p>Failure · {b.check.failure}</p>
        </div>
      )}
      {b.kind !== 'Note' && b.kind !== 'Thought' && (
        <>
          <div className="rule" />
          <div className="row between">
            <small>{b.kind === 'Dialogue' ? 'Who understands' : 'Who observes'}</small>
            <button className="link" onClick={() => edit({ listeners: b.listeners === null ? [] : null })}>
              {b.listeners === null ? 'Limit access' : 'Make public'}
            </button>
          </div>
          {b.listeners !== null && (
            <>
              <p>Private · select additional witnesses</p>
              <People
                people={room.filter((a) => a.id !== b.actor)}
                selected={b.listeners}
                change={(listeners) => edit({ listeners })}
              />
            </>
          )}
          <div>
            {room.map((a) => {
              const v = m.views.get(a.id)!
              return (
                <button key={a.id} className="who" onClick={() => talk(a.id)} title={'Interview ' + a.name}>
                  <Portrait a={a} />
                  <strong>
                    {a.name}
                    {ageAt(a, m.scene) !== undefined ? ' · age ' + ageAt(a, m.scene) : ''}
                  </strong>
                  <span className={v.understands ? 'yes' : v.perceived ? 'warn' : ''}>
                    {v.understands ? <Check /> : v.perceived ? <Ear /> : <EyeOff />}
                    {v.status}
                  </span>
                </button>
              )
            })}
            {!room.length && <p>Add people to this scene to track what they hear.</p>}
          </div>
          <div className="rule" />
          <div className="row between">
            <small>Continuity</small>
            <button className="link" onClick={world}>
              World book
            </button>
          </div>
          <label>
            Information shared
            <select
              disabled={!!b.check || !!b.signal}
              value={b.fact}
              onChange={(e) => edit({ fact: e.target.value, from: '', reviewLink: false })}
            >
              <option value="">No linked fact</option>
              {cut.facts.map((f) => (
                <option key={f.id} value={f.id}>
                  {label(f)}
                </option>
              ))}
            </select>
          </label>
          {b.reviewLink && (
            <div className="inset">
              <p>The line, linked entry or citation changed. Review the account before recording.</p>
              <button className="btn" onClick={() => edit({ reviewLink: false })}>
                Confirm linked account
              </button>
              <button
                className="link"
                onClick={() =>
                  edit({
                    fact: '',
                    from: '',
                    mode: b.kind === 'Dialogue' ? 'Says' : 'Shows',
                    reviewLink: false,
                  })
                }
              >
                Unlink account
              </button>
            </div>
          )}
          {b.fact && encoded(delivery(b)) && (
            <label>
              Account type
              <select
                value={b.mode}
                onChange={(e) => edit({ mode: e.target.value as Beat['mode'], from: '' })}
              >
                {['Shows', 'Says', 'Denies', 'Retells'].map((x) => (
                  <option key={x}>{x}</option>
                ))}
              </select>
            </label>
          )}
          {b.mode === 'Retells' && (
            <label>
              Original account
              <select value={b.from} onChange={(e) => edit({ from: e.target.value })}>
                <option value="">Pick a source</option>
                {sources.map((s) => (
                  <option key={s.beat.id} value={s.beat.id}>
                    {s.publicName} · {s.beat.text}
                  </option>
                ))}
              </select>
            </label>
          )}
          {speaker && (
            <label>
              Requires prior knowledge
              <select value={b.requires} onChange={(e) => edit({ requires: e.target.value })}>
                <option value="">None</option>
                {cut.facts.map((f) => (
                  <option key={f.id} value={f.id}>
                    {label(f)}
                  </option>
                ))}
              </select>
            </label>
          )}
        </>
      )}
      <label>
        Duration in seconds
        <input
          type="number"
          min="1"
          max="600"
          value={b.seconds}
          onChange={(e) => edit({ seconds: Math.min(600, Math.max(1, Math.round(+e.target.value))) })}
        />
      </label>
    </>
  )
}
type Proof = { subject: string; relation: string; target: string; claim: string; statement: string | null }
export function Evidence({ m, all, world, cut, findClaims }: Props) {
  const f = m.linked
  const b = m.beat
  const [proof, set] = useState<Proof>()
  const [error, fail] = useState('')
  const speaker = cut.cast.find((a) => a.id === b.actor)?.name ?? null
  const verb = b.mode
  useEffect(() => {
    if (!f) return
    const ac = new AbortController()
    set(undefined)
    fail('')
    writerRequest<Proof>('/proof', {
      method: 'POST',
      body: JSON.stringify({ subject: f.subject, predicate: f.predicate, target: f.target, speaker, verb }),
      signal: ac.signal,
    })
      .then(set)
      .catch((e) => {
        if (!ac.signal.aborted) fail(e.message)
      })
    return () => ac.abort()
  }, [f, speaker, verb])
  if (b.signal) return <SignalProof m={m} all={all} />
  const trail = historyAt(all, m).filter((x) => x.linked?.id === f?.id)
  return (
    <>
      <small>Evidence trail</small>
      {b.grammar && <GrammarSource g={b.grammar} />}
      {available(b) && (
        <button className="btn" onClick={findClaims}>
          Analyze this beat
        </button>
      )}
      {!f ? (
        <>
          <p>Link information under Direction to trace an account across this cut.</p>
          <button className="btn" onClick={world}>
            Open world book
          </button>
        </>
      ) : (
        <>
          <div className="inset">
            <small>
              {f.category} ·{' '}
              {f.truth === 'Open' ? 'Unverified' : f.truth === 'True' ? 'Established' : 'Refuted'}
            </small>
            <h3>{label(f)}</h3>
            <p>{f.source}</p>
          </div>
          {trail.map((x) => (
            <div key={x.beat.id} className="trace">
              <small>{x.scene.title}</small>
              <strong>
                {x.publicName} · {x.beat.mode}
              </strong>
              <p>{x.beat.text}</p>
              {x.pending && <p className="warn">Held for review · {x.pending}</p>}
              {!x.pending && x.source && <p>Via {x.source.source} · same account</p>}
              <p className="yes">
                {x.pending ? 'Understood by ' : 'Received by '}
                {Array.from(x.views.values())
                  .filter((v) => v.understands)
                  .map((v) => v.listener)
                  .join(', ') || 'nobody'}
              </p>
            </div>
          ))}
          <div className="rule" />
          <small>Laplace · composed on request</small>
          {error ? (
            <p>{error}</p>
          ) : !proof ? (
            <p>Resolving handles…</p>
          ) : (
            <>
              {Object.entries(proof)
                .filter(([, v]) => v)
                .map(([k, v]) => (
                  <div key={k}>
                    <small>{k}</small>
                    <code>{v}</code>
                  </div>
                ))}
              <p>
                {speaker && speaker !== m.publicName ? speaker + ' appeared as ' + m.publicName + '. ' : ''}
                The statement wraps the performer, verb and claim. IDs establish content identity. Use Story
                timelines to record a contextual account.
              </p>
            </>
          )}
        </>
      )}
      {b.inspiration && (
        <div className="inset">
          <small>Draft inspiration</small>
          <p>
            {b.inspiration.subject} · {b.inspiration.relation} · {b.inspiration.value}
          </p>
          <p>{b.inspiration.sources}</p>
          <code>{b.inspiration.claim}</code>
        </div>
      )}
    </>
  )
}
const relations: Record<string, string> = {
  xIntent: 'Motive',
  xReact: 'Reaction',
  oReact: 'Other reaction',
  xEffect: 'Consequence',
  oEffect: 'Effect on others',
  xNeed: 'Prerequisite',
  xWant: 'Next desire',
  oWant: 'Other desire',
  HinderedBy: 'Obstacle',
  isBefore: 'Follows',
  isAfter: 'Precedes',
  xAttr: 'Trait',
  Causes: 'Consequence',
}
type Result = {
  matches: Match[]
  translations: { text: string; language: string; witnesses: number }[]
  suggestions: string[]
}
function Research({ m, edit, insert, cut }: Props) {
  const [mode, choose] = useState<'event' | 'word'>('event')
  const [term, type] = useState(m.beat.cue)
  const [sent, send] = useState(m.beat.cue)
  const [result, set] = useState<Result>()
  const [error, fail] = useState('')
  const [filter, filterBy] = useState('')
  const [other, bind] = useState(
    cut.cast.find((a) => a.id !== m.beat.actor && m.scene.cast.includes(a.id))?.id ?? '',
  )
  const [retry, reload] = useState(0)
  useEffect(() => {
    set(undefined)
    fail('')
    filterBy('')
    if (!sent) return
    const ac = new AbortController()
    writerRequest<Result>('/research', {
      method: 'POST',
      body: JSON.stringify({ term: sent, mode }),
      signal: ac.signal,
    })
      .then(set)
      .catch((e) => {
        if (!ac.signal.aborted) fail(e.message)
      })
    return () => ac.abort()
  }, [sent, mode, retry])
  const search = (v: string) => {
    type(v)
    send(v.trim())
    reload((x) => x + 1)
  }
  const actor = cut.cast.find((a) => a.id === m.beat.actor)
  const y = cut.cast.find((a) => a.id === other)
  const available = Array.from(new Set(result?.matches.map((v) => v.relation)))
  return (
    <>
      <div className="wrap">
        {(['event', 'word'] as const).map((k) => (
          <button
            key={k}
            className="chip"
            aria-pressed={mode === k}
            onClick={() => {
              choose(k)
              search(k === 'event' ? m.beat.cue : '')
            }}
          >
            {k === 'event' ? <GitBranch /> : <Globe2 />}
            {k === 'event' ? 'Consequences' : 'Words'}
          </button>
        ))}
      </div>
      <form
        onSubmit={(e) => {
          e.preventDefault()
          search(term)
        }}
        className="stack"
      >
        <label>
          {mode === 'event' ? 'Event to explore' : 'Word or phrase'}
          <input
            required
            maxLength={512}
            value={term}
            onChange={(e) => type(e.target.value)}
            placeholder={mode === 'event' ? 'PersonX tells a lie' : 'dog'}
          />
        </label>
        <button className="btn primary">
          <ScanLine />
          Query Laplace
        </button>
      </form>
      {mode === 'event' && (
        <>
          <div className="wrap">
            {['PersonX tells a lie', 'PersonX asks a question', 'PersonX makes an excuse'].map((v) => (
              <button key={v} className="link" onClick={() => search(v)}>
                {v}
              </button>
            ))}
          </div>
          <p>Choose what the action means. Explore possible motives and outcomes from the indexed sources.</p>
          {result && result.matches.length > 0 && (
            <>
              <label>
                PersonX · {actor?.name ?? 'No performer'}
                <select value={other} onChange={(e) => bind(e.target.value)}>
                  <option value="">PersonY · Unbound</option>
                  {cut.cast.map((a) => (
                    <option key={a.id} value={a.id}>
                      PersonY · {a.name}
                    </option>
                  ))}
                </select>
              </label>
              {sent !== m.beat.cue && (
                <button className="btn" onClick={() => edit({ cue: sent })}>
                  Link event to this beat
                </button>
              )}
            </>
          )}
        </>
      )}
      {error ? (
        <p role="alert">{error}</p>
      ) : sent && !result ? (
        <p>Following claims…</p>
      ) : (
        result && (
          <>
            {available.length > 0 && (
              <label>
                {result.matches.length} linked claims
                <select value={filter} onChange={(e) => filterBy(e.target.value)}>
                  <option value="">All relations</option>
                  {available.map((k) => (
                    <option value={k} key={k}>
                      {relations[k] ?? k}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {!!result.translations.length && (
              <details>
                <summary>Translations · {result.translations.length}</summary>
                <p>Across senses, grouped by language code.</p>
                {result.translations.map((t, i) => (
                  <p key={i}>
                    {t.language} · {t.text} · {t.witnesses} source{t.witnesses === 1 ? '' : 's'}
                  </p>
                ))}
              </details>
            )}
            {!result.matches.length && !result.translations.length && (
              <p>
                No supported result for “{sent}”. {result.suggestions.length ? 'Try an indexed event.' : ''}
              </p>
            )}
            {result.suggestions.map((v) => (
              <button key={v} className="link" onClick={() => search(v)}>
                {v}
              </button>
            ))}
            {result.matches
              .filter((r) => !filter || r.relation === filter)
              .map((r) => {
                const text = r.value
                  .replaceAll('PersonX', () => (m.beat.actor ? m.publicName : 'PersonX'))
                  .replaceAll('PersonY', () => y?.name ?? 'PersonY')
                const title = relations[r.relation] ?? r.relation
                const draft = beat(title + ' · ' + text, { kind: 'Note', inspiration: r })
                return (
                  <div key={r.claim} className="inset">
                    <small>
                      {title} · {r.subject}
                    </small>
                    <h3>{text}</h3>
                    <details>
                      <summary>
                        {r.witnesses} source{r.witnesses === 1 ? '' : 's'} · {r.relation}
                      </summary>
                      <p>{r.sources}</p>
                      {r.via && <code>via {r.via}</code>}
                      <code>{r.claim}</code>
                    </details>
                    <div className="wrap">
                      <button className="link" onClick={() => insert(draft)}>
                        <Undo2 />
                        Add note
                      </button>
                      <button
                        className="link"
                        onClick={() => insert(draft, title + ' · ' + text.slice(0, 28))}
                      >
                        <GitBranch />
                        Fork cut
                      </button>
                    </div>
                  </div>
                )
              })}
          </>
        )
      )}
    </>
  )
}
