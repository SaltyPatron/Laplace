import { useState, useRef } from 'react'
import { BookOpen, Check, Download, Plus, Trash2, Upload } from 'lucide-react'
import { writerHome, studioPath, StudioAccess, writerRequest } from '@writer-host'
import { checkLife, routes, methods } from './perspective'
import { validGrammar } from './predications'
import { validSignal } from './signals'
import { strips } from './strips'
import { lifetime } from './lifetime'
import { caseFiles } from './caseFiles'
import { active, blank, formats, kinds, sourceKinds, sourceUrl, uid, type Story } from './story'
import { archive, borrowed, signal, air, encore } from './examples'
import { download, Icon } from './tools'
import { allBeats, checkProduction, fromStudio } from './production'
import { Vista } from './Vista'
import { editionGraph, exchange, languagesFor } from './edition'
type Entry = { project: string; witness: string; root: string; title: string }

export const readLibrary = (bookKey: string): Story[] => {
  const saved = localStorage.getItem(bookKey)
  if (!saved) return [borrowed()]
  const books: Story[] = JSON.parse(saved)
  if (!Array.isArray(books) || !books.length) throw Error('Local project index cannot be read.')
  for (const item of books) validate(item)
  return books
}
export function validate(s: Story): Story {
  const str = (x: unknown) => typeof x === 'string'
  const ids = (xs: { id: string }[]) =>
    xs.every((x) => str(x.id) && x.id) && new Set(xs.map((x) => x.id)).size === xs.length
  if (!s || s.version !== 1 || !active(s) || !ids(s.cuts) || ![s.title, s.format, s.premise].every(str))
    throw Error()
  if (
    s.languages &&
    (!Array.isArray(s.languages) ||
      s.languages.some((l) => !str(l.code) || !str(l.name) || !l.code.trim() || !l.name.trim()) ||
      new Set(s.languages.map((l) => l.name)).size !== s.languages.length)
  )
    throw Error()
  for (const c of s.cuts) {
    checkProduction(c)
    const cast = new Set(c.cast.map((a) => a.id))
    const people = (a: string[]) => Array.isArray(a) && a.every((x) => cast.has(x))
    if (
      !str(c.name) ||
      !c.scenes.length ||
      !ids(c.scenes) ||
      !ids(c.cast) ||
      !ids(c.facts) ||
      !ids(c.scenes.flatMap(allBeats))
    )
      throw Error()
    for (const a of c.cast)
      if (
        ![a.name, a.bio, a.role, a.voice, a.color].every(str) ||
        !/^#[a-f0-9]{6}$/i.test(a.color) ||
        !Array.isArray(a.languages) ||
        !a.languages.every(str)
      )
        throw Error()
    for (const a of c.cast) checkLife(a)
    for (const f of c.facts)
      if (
        (f.since !== undefined && !Number.isSafeInteger(f.since)) ||
        ![
          f.subject,
          f.predicate,
          f.target,
          f.source,
          f.category,
          f.truth,
          f.answer ?? '',
          f.question ?? '',
        ].every(str) ||
        !people(f.known) ||
        !['Open', 'True', 'False'].includes(f.truth) ||
        (f.citation !== undefined &&
          (!f.citation ||
            !sourceKinds.includes(f.citation.kind) ||
            ![f.citation.url, f.citation.excerpt, f.citation.locator].every(str) ||
            (f.citation.url !== '' && !sourceUrl(f.citation.url)) ||
            (f.citation.kind === 'Question' && (f.truth !== 'Open' || f.known.length > 0))))
      )
        throw Error()
    for (const sc of c.scenes) {
      if (
        (sc.year !== undefined && !Number.isSafeInteger(sc.year)) ||
        !sc.beats.length ||
        !people(sc.cast) ||
        ![sc.title, sc.slug].every(str)
      )
        throw Error()
      for (const b of allBeats(sc)) {
        if (
          !validSignal(b) ||
          !validGrammar(b.grammar) ||
          (b.grammar !== undefined && (!b.fact || !b.text.includes(b.grammar.passage))) ||
          (b.route !== undefined &&
            (!routes.includes(b.route) ||
              ((b.kind === 'Dialogue' || b.kind === 'Lyric') && !methods.some((x) => x === b.route)))) ||
          ![b.text, b.kind, b.fact, b.mode, b.actor, b.language, b.subtitle, b.requires, b.from, b.cue].every(
            str,
          ) ||
          (b.readings !== undefined &&
            (!Array.isArray(b.readings) ||
              b.readings.some(
                (x) =>
                  ![x.kind, x.id, x.term, x.label, x.detail].every(str) ||
                  !Array.isArray(x.parts) ||
                  !x.parts.length ||
                  !x.parts.every((p) => str(p) && p.length > 0),
              ))) ||
          (b.newConversation !== undefined && typeof b.newConversation !== 'boolean') ||
          (b.reviewLink !== undefined && typeof b.reviewLink !== 'boolean') ||
          !kinds.includes(b.kind) ||
          !['Says', 'Denies', 'Shows', 'Retells'].includes(b.mode) ||
          (b.actor && !cast.has(b.actor)) ||
          (b.listeners !== null && !people(b.listeners)) ||
          !Number.isInteger(b.seconds) ||
          b.seconds < 1 ||
          b.seconds > 600
        )
          throw Error()
        if (
          b.check &&
          (![b.check.title, b.check.person, b.check.when, b.check.success, b.check.failure].every(str) ||
            ![b.check.die, b.check.difficulty, b.check.modifier].every(Number.isInteger) ||
            b.check.die < 1 ||
            b.check.die > 20 ||
            b.text !==
              (b.check.die + b.check.modifier >= b.check.difficulty ? b.check.success : b.check.failure))
        )
          throw Error()
        if (
          b.inspiration &&
          ![
            b.inspiration.subject,
            b.inspiration.value,
            b.inspiration.claim,
            b.inspiration.relation,
            b.inspiration.sources ?? '',
          ].every(str)
        )
          throw Error()
      }
    }
  }
  return { ...s, id: uid() }
}
export function Library({
  books,
  open,
  remove,
}: {
  books: Story[]
  open: (s: Story) => void
  remove: (id: string) => void
}) {
  const input = useRef<HTMLInputElement>(null)
  const [title, name] = useState(''),
    [format, pick] = useState<string>(formats[0]),
    [premise, write] = useState('')
  const [error, fail] = useState('')
  const [entries, list] = useState<Entry[]>()
  const [busy, wait] = useState('')
  async function load(entry?: Entry) {
    fail('')
    wait(entry ? 'Checking the recorded edition…' : 'Reading your witnesses…')
    try {
      if (!entry) {
        list(await writerRequest<Entry[]>('/library'))
        return
      }
      const story = validate(await writerRequest<Story>('/library/' + entry.project + '/' + entry.witness))
      story.id = entry.project
      const iso = await languagesFor(story)
      const matches = async (graph: ReturnType<typeof editionGraph>) => {
        const check = await exchange(graph, 'inspect')
        return (
          check.verified &&
          check.ids[graph.root] === entry.root &&
          check.editions.some((e) => e.witness === entry.witness && e.root === entry.root)
        )
      }
      const graph = editionGraph(story, iso)
      // Verify older roots exactly, then open the rechecked draft for editing.
      if (
        !(await matches(graph)) &&
        !(
          graph.cuts.some((c) => c.rows.some((r) => r.pending || r.beat.from)) &&
          (await matches(editionGraph(story, iso, true)))
        )
      )
        throw Error('The restored fields no longer reproduce this edition. Your drafts are unchanged.')
      // Preserve any existing draft. The copy can be recorded as a separate project.
      if (books.some((b) => b.id === story.id)) story.id = uid()
      open(story)
    } catch (e) {
      fail(e instanceof Error ? e.message : 'Could not read this edition.')
    } finally {
      wait('')
    }
  }
  return (
    <div className="interview">
      <section className="stack">
        <small>On this browser</small>
        {books.map((s, i) => (
          <div className="row" key={s.id}>
            <button className="pick grow" onClick={() => open(s)}>
              {s.title}
              {i === 0 && <Check />}
              <span>
                {s.format} · {s.cuts.length} cut{s.cuts.length === 1 ? '' : 's'}
              </span>
            </button>
            <Icon
              title="Back up draft"
              onClick={() =>
                download(s.title + '.floor.json', JSON.stringify(s, null, 2), 'application/json')
              }
            >
              <Download />
            </Icon>
            <Icon
              disabled={!i}
              title="Remove draft"
              onClick={() => {
                if (confirm('Remove “' + s.title + '” from this browser?')) remove(s.id)
              }}
            >
              <Trash2 />
            </Icon>
          </div>
        ))}
        <input
          ref={input}
          type="file"
          hidden
          accept=".json"
          onChange={async (e) => {
            const file = e.target.files?.[0]
            if (!file) return
            try {
              if (file.size > 4000000) throw Error()
              const data = JSON.parse(await file.text())
              open(validate(data.schema === 'studio-project-v1' ? fromStudio(data) : data))
            } catch {
              fail('Choose a complete .studio.json transfer or .floor.json backup under 4 MB.')
            }
            e.target.value = ''
          }}
        />
        <button className="btn" onClick={() => input.current?.click()}>
          <Upload />
          Restore a backup
        </button>
        <p>Open a .floor.json backup or .studio.json transfer with every take and private note.</p>
        <div className="rule" />
        <small>Recorded in Laplace</small>
        <button className="btn" disabled={!!busy} onClick={() => void load()}>
          {entries ? 'Refresh editions' : 'Find my editions'}
        </button>
        {busy && <span role="status">{busy}</span>}
        {entries?.length === 0 && (
          <p>No recorded editions for this identity. Use Story timelines to record one.</p>
        )}
        {entries?.map((entry) => (
          <button className="pick" key={entry.witness} disabled={!!busy} onClick={() => void load(entry)}>
            {entry.title}
            <span>
              {books.some((b) => b.id === entry.project) ? 'Open separate copy' : 'Restore project'} ·{' '}
              {entry.root.slice(0, 12)}
            </span>
          </button>
        ))}
        <StudioAccess books={books} open={open} fail={fail} />
        {error && <p role="alert">{error}</p>}
      </section>
      <section className="stack">
        <form
          className="stack"
          onSubmit={(e) => {
            e.preventDefault()
            open(blank(title.trim(), format, premise))
          }}
        >
          <small>New project</small>
          <label>
            Title
            <input
              required
              value={title}
              onChange={(e) => name(e.target.value)}
              placeholder="Untitled story"
            />
          </label>
          <label>
            Format
            <select value={format} onChange={(e) => pick(e.target.value)}>
              {formats.map((f) => (
                <option key={f}>{f}</option>
              ))}
            </select>
          </label>
          <label>
            Premise
            <textarea value={premise} onChange={(e) => write(e.target.value)} rows={2} />
          </label>
          <button disabled={!title.trim()} className="btn primary">
            <Plus />
            Create project
          </button>
        </form>
        <small>Case files · Explore sources in Story timelines</small>
        {caseFiles.map(({ title, description, create }, i) => (
          <button key={title} className="cover" onClick={() => open(create())}>
            <Vista variant={i + 1} />
            <strong>{title}</strong>
            <span>{description}</span>
          </button>
        ))}
        <small>Start from an example</small>
        {[borrowed, signal, archive, air, encore, lifetime, strips].map((make, i) => (
          <button key={i} className="cover" onClick={() => open(make())}>
            <Vista variant={i} />
            <strong>
              {
                [
                  'The Borrowed Name',
                  'Last Transmission',
                  'The Flood Register',
                  'Nine Minutes Late',
                  'After the Encore',
                  'The Map Room',
                  'The Third Strip',
                ][i]
              }
            </strong>
            <span>
              {
                [
                  'Campaign · a false identity',
                  'Screenplay · two languages',
                  'History · conflicting accounts',
                  'Audio drama · a rumor on live radio',
                  'Music · a missing prop handoff',
                  'Novel · ages 3, 8, 15 and 20',
                  'Novel · learning a code from experience',
                ][i]
              }
            </span>
          </button>
        ))}
      </section>
    </div>
  )
}
export function Showcase() {
  return (
    <div className="floor showcase">
      <header>
        <a className="brand" href={writerHome}>
          <img src="/floor.svg" />
          The Cutting Floor
        </a>
        <a className="btn" href={studioPath}>
          Team studio
        </a>
      </header>
      <section>
        <Vista />
        <div>
          <small>Story tools powered by Laplace</small>
          <h1>
            Who knows what,
            <br />
            and when?
          </h1>
          <p>
            Write a scene once. Read it through every character’s eyes. Catch a secret escaping three scenes
            too early.
          </p>
          <a className="btn primary" href={writerHome}>
            <BookOpen />
            Open the writing desk
          </a>
        </div>
      </section>
      <div className="pitches">
        {[
          [
            '01 / Screenwriters',
            'Test the reveal',
            'Hear a line in context. Fork the moment a character lies and see which later lines lose their source.',
          ],
          [
            '02 / Production teams',
            'Prepare a table read',
            'Export a screenplay, actor-specific pages and an evidence report. Keep private direction out of the handout.',
          ],
          [
            '03 / World builders',
            'Ask the cast',
            'Rehearse a conversation from the memories available at that beat. Send selected answers to a clean audience screen.',
          ],
        ].map(([n, t, b]) => (
          <article key={n}>
            <small>{n}</small>
            <h2>{t}</h2>
            <p>{b}</p>
          </article>
        ))}
      </div>
      <p>
        Drafts autosave in this browser. Recording an edition sends all cuts and private notes to the shared
        Laplace development database. Export a backup before moving devices.
      </p>
    </div>
  )
}
