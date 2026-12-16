import { ageAt, ability, historyAt } from './perspective'
import { useEffect, useState } from 'react'
import { Mic, MonitorPlay, Send, Volume2, Square, Plus } from 'lucide-react'
import { beat, label, type Cut, type Moment, type Beat, type Memory } from './story'
import { say, Icon } from './tools'
import { Vista } from './Vista'
import { writerRequest, stagePath } from '@writer-host'
type Card = { name: string; question: string; answer: string }
type Turn = Card & { source: string; cue: string }
type Prompt = { question: string; answer: string; source: string; topics: string[] }
const channel = (id: string) => new BroadcastChannel('floor-' + id)
export function Stage() {
  const [card, show] = useState<Card>()
  useEffect(() => {
    const c = channel(location.hash.slice(1))
    c.onmessage = (e) => show(e.data)
    c.postMessage('ready')
    const tell = () => c.postMessage('closed')
    window.addEventListener('pagehide', tell)
    return () => {
      window.removeEventListener('pagehide', tell)
      c.close()
    }
  }, [])
  return (
    <div className="floor stage">
      <Vista />
      <section>
        <small>The Cutting Floor · {card ? 'On stage' : 'Stand by'}</small>
        {card && (
          <>
            <h1>{card.name}</h1>
            <p>{card.question}</p>
            <blockquote>{card.answer}</blockquote>
          </>
        )}
      </section>
    </div>
  )
}
function reply(m: Memory, a: string) {
  if (m.mode === 'Knows' && m.fact.answer && m.fact.known.length === 1) return m.fact.answer
  if (m.mode === 'Knows')
    return (m.denied ? 'I know this is false — ' : 'I know this — ') + label(m.fact) + '.'
  if (m.mode === 'Shows') return 'I remember this. ' + m.quote
  if (m.source === a) return m.quote
  return m.route && m.route !== 'Speech'
    ? m.source + ' · ' + m.route + ' — ' + m.quote
    : m.source + ' said, “' + m.quote + '”'
}
export function Interview({
  cut,
  m,
  all,
  initial,
  insert,
}: {
  cut: Cut
  m: Moment
  all: Moment[]
  initial: string
  insert: (b: Beat) => void
}) {
  const [id, choose] = useState(initial)
  const [q, ask] = useState('')
  const [turns, set] = useState<Turn[]>([])
  const [voice, pick] = useState('')
  const [rate, speed] = useState(1)
  const [notice, notify] = useState('')
  const [live, connect] = useState<BroadcastChannel>()
  const [ready, mark] = useState(false)
  const [screenClosed, closed] = useState(false)
  const [pending, busy] = useState(false)
  const [voices, load] = useState<SpeechSynthesisVoice[]>([])
  useEffect(() => {
    const s = window.speechSynthesis
    const refresh = () => load(s?.getVoices().filter((v) => v.localService) ?? [])
    refresh()
    s?.addEventListener('voiceschanged', refresh)
    return () => {
      s?.removeEventListener('voiceschanged', refresh)
      s?.cancel()
    }
  }, [])
  useEffect(
    () => () => {
      live?.postMessage(null)
      live?.close()
    },
    [live],
  )
  const a = cut.cast.find((x) => x.id === id)
  const history = a ? historyAt(all, m) : all.slice(0, all.indexOf(m) + 1)
  const age = a ? ageAt(a, m.scene) : undefined
  const publicName = a
    ? (history.filter((x) => x.beat.actor === id).at(-1)?.publicName ?? a.name)
    : 'Narrator'
  const memories = m.memory.get(id) ?? []

  const prompts: Prompt[] = memories.map((x) => ({
    topics: [x.fact.subject, x.fact.target],
    question: x.fact.question || 'What do you remember about ' + x.fact.target + '?',
    answer: reply(x, a!.name),
    source:
      [x.source, x.route].filter(Boolean).join(' · ') +
      ' · ' +
      (x.denied ? 'Negative account' : x.mode) +
      ' · ' +
      label(x.fact),
  }))
  for (const x of history) {
    const view = x.views.get(id)
    if (
      (a && x.pending) ||
      (!x.beat.text && !x.beat.signal) ||
      x.beat.kind === 'Note' ||
      x.beat.kind === 'Thought' ||
      (a && !view?.perceived)
    )
      continue
    if (a && view?.reading) {
      const r = view.reading
      const sources = Array.from(new Set(r.parts.flat().map((p) => p.lesson))).map((lesson) => {
        const l = history.find((y) => y.beat.id === lesson)!
        return l.scene.title + ' · beat ' + (l.scene.beats.indexOf(l.beat) + 1)
      })
      prompts.push({
        question:
          'What did the signs mean in ' +
          x.scene.title +
          ', beat ' +
          (x.scene.beats.indexOf(x.beat) + 1) +
          '?',
        answer:
          r.meaning ??
          (r.state === 'Conflict'
            ? 'I have conflicting meanings for these signs.'
            : 'I can’t read the full message.'),
        topics: r.meaning ? r.parts.map((p) => p[0].term) : [],
        source: [x.beat.signal!.system, r.state, ...sources].join(' · '),
      })
      continue
    }
    const person = a ? view!.name : x.publicName
    const spoken = x.beat.kind === 'Dialogue' && (!x.beat.route || x.beat.route === 'Speech')
    const answer =
      a && !view!.understands
        ? view!.route === 'Speech'
          ? 'I heard ' + person + ' speaking, but I couldn’t understand the words.'
          : 'I noticed the message but could not understand it.'
        : spoken && x.beat.actor !== id
          ? person + ' said, “' + x.beat.text + '”'
          : x.beat.text
    prompts.push({
      topics: [...(x.beat.check ? [x.beat.check.title] : []), ...(spoken ? [person] : [])],
      question:
        'Remember ' +
        (spoken ? person + ' speaking' : 'what happened') +
        ' in scene ' +
        (cut.scenes.indexOf(x.scene) + 1) +
        ', beat ' +
        (x.scene.beats.indexOf(x.beat) + 1) +
        '?',
      answer,
      source:
        x.scene.title +
        ' · ' +
        (x.beat.route ?? x.beat.kind) +
        (x.beat.check ? ' · d20 ' + x.beat.check.die : ''),
    })
  }
  const fallback = a ? 'I don’t have an account of that.' : 'That isn’t established in this cut.'
  async function answer(question: string, specific?: (typeof prompts)[number]) {
    const query = question.trim()
    if (!query) return
    const exact = prompts.filter(
      (p) => p.question.localeCompare(query, undefined, { sensitivity: 'base' }) === 0,
    )
    // Free text locates quoted passages. No unstated facts are inferred from overlapping words.
    let hits = specific
      ? [specific]
      : exact.length
        ? exact
        : prompts.filter((p) => p.answer.toLocaleLowerCase().includes(query.toLocaleLowerCase()))
    let cue = ''
    if (!hits.length) {
      const topics = Array.from(new Set(prompts.flatMap((p) => p.topics)))
      if (topics.length) {
        busy(true)
        try {
          const related = await writerRequest<{ text: string; id: string }[]>('/recall', {
            method: 'POST',
            body: JSON.stringify({ question: query, topics }),
          })
          hits = prompts.filter((p) => p.topics.some((t) => related.some((r) => r.text === t)))
          cue = related.map((r) => r.text + ' · ' + r.id).join(' / ')
        } catch {
          notify('Laplace topic search unavailable. You can still choose a memory.')
        } finally {
          busy(false)
        }
      }
    }
    const unique = Array.from(new Set(hits.map((p) => p.answer)))
    set([
      {
        name: publicName,
        question: query,
        cue,
        answer: unique.join('\n') || fallback,
        source: hits.map((p) => p.source).join(' · ') || 'No matching recollection',
      },
      ...turns,
    ])
    ask('')
  }
  function openStage() {
    const key = crypto.randomUUID(),
      bus = channel(key)
    bus.onmessage = (e) => {
      if (e.data === 'ready') mark(true)
      if (e.data === 'closed') {
        mark(false)
        closed(true)
      }
    }
    closed(false)
    mark(false)
    connect(bus)
    window.open(stagePath + '#' + key, '_blank', 'noopener,noreferrer')
  }
  return (
    <div className="interview">
      <section className="stack">
        <label>
          Interview at this beat
          <select
            disabled={pending}
            value={id}
            onChange={(e) => {
              choose(e.target.value)
              set([])
              ask('')
              window.speechSynthesis?.cancel()
            }}
          >
            <option value="">Narrator / GM</option>
            {cut.cast.map((x) => (
              <option key={x.id} value={x.id}>
                {x.name}
              </option>
            ))}
          </select>
        </label>
        <p>
          {a
            ? a.voice || 'Recall is limited to this character’s experiences.'
            : 'Narrator can recall every played event, including private checks. Review before sharing.'}
        </p>
        <label>
          Device voice
          <select value={voice} onChange={(e) => pick(e.target.value)}>
            <option value="">System default</option>
            {voices.map((v) => (
              <option key={v.voiceURI} value={v.voiceURI}>
                {v.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Speed · {rate}×
          <input
            type="range"
            value={rate}
            min=".65"
            max="1.5"
            step=".05"
            onChange={(e) => speed(+e.target.value)}
          />
        </label>
        <button className="btn" onClick={openStage}>
          <MonitorPlay />
          Open audience window
        </button>
        {live && (
          <button className="link" onClick={() => live.postMessage(null)}>
            Clear audience window
          </button>
        )}
        <p>
          {screenClosed
            ? 'Audience window closed.'
            : live && !ready
              ? 'Waiting for audience window…'
              : 'Only lines you send appear on the audience screen.'}
        </p>
        {notice && <p role="alert">{notice}</p>}
      </section>
      <section className="stack">
        <small>
          {m.scene.title} · through beat {m.scene.beats.indexOf(m.beat) + 1}
        </small>
        <h2>
          {publicName}
          {age !== undefined && age >= 0 ? ' · age ' + age : ''}
        </h2>
        {a && !ability(a, m.scene) && <p className="warn">No life stage is available at this point.</p>}
        <form
          className="row"
          onSubmit={(e) => {
            e.preventDefault()
            answer(q)
          }}
        >
          <input
            maxLength={512}
            disabled={pending}
            value={q}
            onChange={(e) => ask(e.target.value)}
            aria-label="Ask a question"
            placeholder="Ask a saved question or search a phrase"
          />
          <button className="btn primary" disabled={pending} aria-label="Ask">
            <Send />
          </button>
        </form>
        <p>
          Ask a saved question, quote a line, or mention a topic such as Elvish. Topic search sends the
          question and available topic labels to Laplace.
        </p>
        {turns.map((t, i) => (
          <div className="inset" key={turns.length - i}>
            <small>{t.question}</small>
            {t.cue && (
              <>
                <p>Related memories · check relevance before use</p>
                <code>{t.cue}</code>
              </>
            )}
            <h3>{t.answer}</h3>
            <p>{t.source}</p>
            <div className="wrap">
              <button
                className="link"
                onClick={() =>
                  notify(say(t.answer, voice, rate) ? '' : 'No local speech voice available on this device.')
                }
              >
                <Volume2 />
                Listen
              </button>
              <Icon title="Stop voice" onClick={() => window.speechSynthesis?.cancel()}>
                <Square />
              </Icon>
              <button
                className="link"
                disabled={!ready}
                onClick={() =>
                  live?.postMessage({
                    name: t.name,
                    question: t.cue ? 'From memory' : t.question,
                    answer: t.answer,
                  })
                }
              >
                <Mic />
                Send to stage
              </button>
              <button
                className="link"
                onClick={() =>
                  insert(
                    beat(t.answer, {
                      kind: a ? 'Dialogue' : 'Action',
                      actor: id,
                      mode: a ? 'Says' : 'Shows',
                      language: a?.languages[0] ?? '',
                      listeners: [],
                    }),
                  )
                }
              >
                <Plus />
                Insert privately
              </button>
            </div>
          </div>
        ))}
        <small>Available memories · {prompts.length}</small>
        {prompts.map((p, i) => (
          <button key={i} className="pick" disabled={pending} onClick={() => answer(p.question, p)}>
            {p.question}
            <span>{p.source}</span>
          </button>
        ))}
      </section>
    </div>
  )
}
