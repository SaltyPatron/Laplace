import { historyAt } from './perspective'
import { useEffect, useMemo, useRef, useState } from 'react'
import {
  ArrowDown,
  ArrowUp,
  BookOpen,
  Check,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Clapperboard,
  Dices,
  Download,
  Ellipsis,
  Fingerprint,
  GitBranch,
  Globe2,
  Headphones,
  LibraryBig,
  Lock,
  Menu,
  MessageCircle,
  Mic,
  PanelRight,
  Pause,
  Pencil,
  Play,
  Plus,
  Redo2,
  ScanEye,
  Settings2,
  SkipBack,
  Trash2,
  Undo2,
  Users,
  Volume2,
} from 'lucide-react'
import {
  active,
  actor,
  beat,
  clock,
  cloneCut,
  pad,
  projection,
  replay,
  scene,
  type Actor,
  type Beat,
  type Cut,
  type Fact,
  type Moment,
  type Scene,
  type Story,
} from './story'
import { Library, readLibrary } from './Library'
import { draftKey, showcasePath } from '@writer-host'
import { CastEditor, Cuts, SceneEditor, World } from './Editors'
import { Export, Report } from './Report'
import { allBeats } from './production'
import { Inspector } from './Inspector'
import { linked, Production } from './ProductionPanel'
import { ClaimReview } from './ClaimReview'
import { Timeline } from './Timeline'
import { Interview } from './Interview'
import { Check as Roll } from './Check'
import { Icon, Modal, Portrait, say } from './tools'
import { Vista } from './Vista'
import './floor.css'

type Panel =
  | 'Library'
  | 'Project & cuts'
  | 'Find claims'
  | 'World book'
  | 'Performer'
  | 'Scene'
  | 'Export'
  | 'Continuity'
  | 'Production'
  | 'Story timelines'
  | 'Interview'
  | 'Record a check'
  | 'Add beat'
type History = { past: Story[]; future: Story[]; last: string; time: number }
function fresh(): History {
  return { past: [], future: [], last: '', time: 0 }
}
const currentBeat = (s: Story) =>
  active(s).scenes[0].beats.find((b) => b.subtitle) ?? active(s).scenes[0].beats[0]
export default function Desk() {
  const [bookKey] = useState(draftKey)
  const [books, library] = useState(() => readLibrary(bookKey))
  const [conflict, conflicted] = useState(false)
  const [story, ...rest] = books
  const c = active(story)
  const [selected, select] = useState(currentBeat(story).id)
  const rows = useMemo(() => replay(c), [c])
  const m = rows.find((x) => x.beat.id === selected) ?? rows[0],
    sc = m.scene,
    b = m.beat
  const idx = sc.beats.indexOf(b),
    pos = rows.indexOf(m),
    sn = c.scenes.indexOf(sc)
  const [panel, panelTo] = useState<Panel>()
  const [side, drawer] = useState('')
  const [editing, change] = useState<Actor>()
  const [draft, start] = useState<Scene>()
  const [guest, invite] = useState('')
  const [mode, view] = useState('Write')
  const [narrate, aloud] = useState(false)
  const [voiceError, voiceMsg] = useState('')
  const [pov, as] = useState('audience')
  const [playing, play] = useState(false)
  const [saved, status] = useState('')
  const [collapsed, fold] = useState(false)
  const hist = useRef(fresh())
  const visible = mode === 'Write' ? rows : rows.filter((x) => projection(x, pov))
  const stage = visible.filter((x) => x.scene === sc)
  const issues = rows.filter((x) => x.issues.length > 0)
  const room = c.cast.filter((x) => sc.cast.includes(x.id))
  const hide = () => panelTo(undefined)
  const open = (p: Panel) => {
    play(false)
    drawer('')
    panelTo(p)
  }
  function jump(x: Moment) {
    select(x.beat.id)
    hide()
    drawer('')
  }
  function persist(next: Story[]) {
    library(next)
    if (conflict) {
      status('Another tab changed drafts · export a backup')
      return
    }
    try {
      localStorage.setItem(bookKey, JSON.stringify(next))
      status('Saved locally')
    } catch {
      status('Storage full · export a backup')
    }
  }
  useEffect(() => {
    persist(books)
    const other = (e: StorageEvent) => {
      if (e.key === bookKey) {
        conflicted(true)
        status('Another tab changed drafts · export a backup')
      }
    }
    window.addEventListener('storage', other)
    return () => window.removeEventListener('storage', other)
  }, [])
  function publish(next: Story, group = '') {
    const h = hist.current
    if (!group || h.last !== group || Date.now() - h.time > 900) h.past = [...h.past.slice(-49), story]
    h.time = Date.now()
    h.last = group
    h.future = []
    persist([next, ...rest])
  }
  function undo(forward = false) {
    const h = hist.current
    const next = (forward ? h.future : h.past).pop()
    if (!next) return
    ;(forward ? h.past : h.future).push(story)
    h.last = ''
    persist([next, ...rest])
    play(false)
  }
  function patch(changes: Partial<Cut>, group = '', fork = '') {
    const next = { ...c, ...changes }
    if (fork) {
      const alt = cloneCut(next, fork)
      publish({ ...story, active: alt.id, cuts: [...story.cuts, alt] })
    } else publish({ ...story, cuts: story.cuts.map((x) => (x === c ? next : x)) }, group)
  }
  function update(beats: Beat[], group = '', fork = '', entry?: Fact) {
    patch(
      {
        scenes: c.scenes.map((x) => (x === sc ? { ...x, beats } : x)),
        facts: entry ? [...c.facts, entry] : c.facts,
      },
      group,
      fork,
    )
  }
  const edit = (delta: Partial<Beat>, line = b) =>
    update(
      sc.beats.map((x) =>
        x === line
          ? {
              ...x,
              ...delta,
              ...(x.origin &&
              ((delta.text !== undefined && delta.text !== x.text) ||
                (delta.kind !== undefined && delta.kind !== x.kind) ||
                (delta.actor !== undefined && delta.actor !== x.actor))
                ? { revised: true }
                : {}),
              ...(delta.text !== undefined && delta.text !== x.text && x.fact ? { reviewLink: true } : {}),
              ...(x.grammar &&
              ((delta.text !== undefined && delta.text !== x.text) ||
                (delta.fact !== undefined && delta.fact !== x.fact))
                ? { grammar: undefined }
                : {}),
            }
          : x,
      ),
      line.id + Object.keys(delta).join(','),
    )
  function insert(line: Beat, fork = '', entry?: Fact) {
    const list = [...sc.beats]
    list.splice(idx + 1, 0, line)
    update(list, '', fork, entry)
    select(line.id)
    hide()
    drawer('')
    view('Write')
    if (!line.text)
      setTimeout(() => document.querySelector<HTMLTextAreaElement>('.beat.chosen textarea')?.focus(), 30)
  }
  function addPerson(a?: Actor) {
    change(a ?? actor('', c.cast.length))
    open('Performer')
  }
  function addScene(s?: Scene) {
    start(
      s ??
        scene(
          '',
          c.cast.map((x) => x.id),
        ),
    )
    open('Scene')
  }
  function talk(id: string) {
    invite(id)
    open('Interview')
  }
  function move(d: number) {
    const list = [...sc.beats]
    list.splice(idx, 1)
    list.splice(idx + d, 0, b)
    update(list)
  }
  function remove() {
    if (linked(c, b.id)) {
      alert(
        'This beat anchors a take or continuity change. Remove the link in Production before deleting it.',
      )
      return
    }
    if (b.check && !confirm('Remove this recorded check from the cut?')) return
    const list = sc.beats.filter((x) => x !== b)
    if (!list.length) list.push(beat())
    update(list)
    select(list[Math.min(idx, list.length - 1)].id)
  }
  useEffect(() => {
    if (mode !== 'Rehearse' || !narrate || !playing) return
    const text = projection(m, pov)?.text
    if (text && !say(text, '', 1)) voiceMsg('No device voice available.')
    return () => window.speechSynthesis?.cancel()
  }, [b, mode, pov, narrate, playing])
  useEffect(() => {
    if (!playing) return
    const timer = setTimeout(() => {
      const next = visible.find((x) => rows.indexOf(x) > pos)
      if (next) select(next.beat.id)
      else play(false)
    }, b.seconds * 1000)
    return () => clearTimeout(timer)
  }, [playing, b, mode, pov])
  useEffect(() => {
    document.querySelector('.beat.chosen')?.scrollIntoView({ block: 'nearest' })
  }, [selected, mode, c.id])
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (panel) return
      if (e.key === 'Escape') drawer('')
      if (e.ctrlKey || e.metaKey) {
        if (e.key === 'Enter' && mode === 'Write') {
          e.preventDefault()
          insert(beat())
        }
        if (e.key.toLowerCase() === 'z') {
          e.preventDefault()
          undo(e.shiftKey)
        }
        if (e.key.toLowerCase() === 's') {
          e.preventDefault()
          persist(books)
        }
      }
    }
    window.addEventListener('keydown', key)
    return () => window.removeEventListener('keydown', key)
  })
  const artist = editing
  const unused =
    artist &&
    c.cast.includes(artist) &&
    !linked(c, artist.id) &&
    !rows.some((x) => x.beat.actor === artist.id || x.beat.listeners?.includes(artist.id)) &&
    !c.facts.some((f) => f.known.includes(artist.id))
  const v = projection(m, pov)
  const variant = (story.format === 'Screenplay' ? 1 : story.format === 'History' ? 2 : sn) % 3
  const prior = visible.filter((x) => rows.indexOf(x) < pos).at(-1),
    next = visible.find((x) => rows.indexOf(x) > pos)
  return (
    <div className="floor desk">
      <header className="bar">
        <div className="row">
          <span className="onSmall">
            <Icon title="Open story navigation" onClick={() => drawer(side === 'left' ? '' : 'left')}>
              <Menu />
            </Icon>
          </span>
          <button className="brand" onClick={() => open('Library')}>
            <img src="/floor.svg" />
            <span>The Cutting Floor</span>
          </button>
        </div>
        <nav className="switch">
          {['Write', 'Rehearse', 'Read'].map((x, i) => (
            <button
              key={x}
              aria-pressed={mode === x}
              onClick={() => {
                view(x)
                play(false)
                drawer('')
              }}
            >
              {[<Pencil />, <Headphones />, <BookOpen />][i]}
              {x}
            </button>
          ))}
        </nav>
        <div className="row actions">
          <span className={'saved ' + (saved.includes('full') || conflict ? 'warn' : '')}>
            <Check />
            {saved}
          </span>
          <Icon title="Undo" disabled={!hist.current.past.length} onClick={() => undo()}>
            <Undo2 />
          </Icon>
          <Icon title="Redo" disabled={!hist.current.future.length} onClick={() => undo(true)}>
            <Redo2 />
          </Icon>
          <button className="btn primary" aria-label="Export" onClick={() => open('Export')}>
            <Download />
            <span>Export</span>
          </button>
          <span className="onSmall">
            <Icon title="Open direction" onClick={() => drawer(side === 'right' ? '' : 'right')}>
              <PanelRight />
            </Icon>
          </span>
        </div>
      </header>
      {(conflict || saved.includes('full')) && (
        <button onClick={() => open('Export')} className="warn">
          {saved}
        </button>
      )}
      <div className={'work ' + (mode === 'Write' ? '' : 'preview') + ' ' + side}>
        {side && <button className="backdrop" aria-label="Dismiss panel" onClick={() => drawer('')} />}
        <aside className="rail">
          <button className="project" onClick={() => open('Library')}>
            <small>{story.format}</small>
            <h2>
              {story.title} <ChevronDown />
            </h2>
          </button>
          <button className="cut" onClick={() => open('Project & cuts')}>
            <GitBranch />
            {c.name}
            <ChevronDown />
          </button>
          <div className="row between">
            <small>Scenes · {pad(c.scenes.length)}</small>
            <Icon title="Add scene" onClick={() => addScene()}>
              <Plus />
            </Icon>
          </div>
          <div className="menuList">
            {c.scenes.map((s, i) => (
              <button
                key={s.id}
                className="sceneNav"
                aria-pressed={s === sc}
                onClick={() => {
                  select(s.beats[0].id)
                  drawer('')
                  play(false)
                }}
                onDoubleClick={() => addScene(s)}
              >
                <span>{pad(i + 1)}</span>
                <strong>{s.title}</strong>
                {s === sc ? <Ellipsis /> : null}
              </button>
            ))}
          </div>
          <div className="row between">
            <small>Cast · {pad(c.cast.length)}</small>
            <Icon title="Add performer" onClick={() => addPerson()}>
              <Plus />
            </Icon>
          </div>
          <div className="menuList">
            {c.cast.map((a) => (
              <button key={a.id} className="actor" onClick={() => addPerson(a)}>
                <Portrait a={a} />
                <div>
                  <strong>{a.name}</strong>
                  <span>{a.role || a.languages.join(' · ')}</span>
                </div>
              </button>
            ))}
          </div>
          <div className="railBottom">
            <button onClick={() => open('Production')}>
              <Clapperboard />
              Production
            </button>
            <button onClick={() => open('World book')}>
              <Globe2 />
              World book <span>{c.facts.length}</span>
            </button>
            <button onClick={() => open('Find claims')}>
              <ScanEye /> Find claims
            </button>
            <button onClick={() => open('Story timelines')}>
              <GitBranch /> Story timelines
            </button>
            <button onClick={() => open('Continuity')}>
              <Fingerprint />
              Continuity <span className={issues.length ? 'warn' : 'yes'}>{issues.length || <Check />}</span>
            </button>
            <button onClick={() => talk(b.actor || c.cast[0]?.id || '')}>
              <Mic />
              Interview cast
            </button>
            <button onClick={() => open('Library')}>
              <LibraryBig />
              Projects
            </button>
            <a href={showcasePath}>
              <Users />
              Writers & studios
            </a>
          </div>
        </aside>
        <main className="page">
          <div className="scroll">
            <div className="hero">
              <Vista variant={variant} />
              <div>
                <small>
                  Scene {pad(sn + 1)} <i /> {clock(sc.beats.reduce((t, x) => t + x.seconds, 0))}
                </small>
                <h1>{sc.title}</h1>
                <p>{sc.slug}</p>
              </div>
              <Icon title="Edit scene" onClick={() => addScene(sc)}>
                <Settings2 />
              </Icon>
            </div>
            {mode === 'Write' ? (
              <div className="script">
                <div className="row between sceneTools">
                  <div className="row">
                    <Clapperboard />
                    <small>{sc.beats.length} beats</small>
                  </div>
                  <div className="row">
                    <button className="link" onClick={() => open('Record a check')}>
                      <Dices />
                      Roll check
                    </button>
                    <button className="link" onClick={() => talk('')}>
                      <Mic />
                      Narrator
                    </button>
                  </div>
                </div>
                {stage.map((x) => {
                  const line = x.beat,
                    who = c.cast.find((a) => a.id === line.actor),
                    chosen = x === m
                  const dialogue = line.kind === 'Dialogue' || line.kind === 'Lyric'
                  const check = line.check
                  return (
                    <article
                      key={line.id}
                      className={'beat ' + (chosen ? 'chosen ' : '') + (dialogue ? 'dialogue' : 'action')}
                      onClick={() => select(line.id)}
                    >
                      <span className="number">{pad(sc.beats.indexOf(line) + 1)}</span>
                      <section>
                        <div className="beatTop">
                          <strong style={{ color: who?.color }}>
                            {dialogue
                              ? x.publicName
                              : check
                                ? check.title
                                : line.kind === 'Disguise'
                                  ? (who?.name ?? '') + ' · Disguise'
                                  : line.kind}
                          </strong>
                          {dialogue && line.language && <span className="lang">{line.language}</span>}
                          {line.listeners !== null && <Lock />}
                          {x.linked && (
                            <span title={x.linked.category}>
                              <GitBranch />
                            </span>
                          )}
                          {line.inspiration && <Fingerprint />}
                          {x.issues.length > 0 && (
                            <span className="warn" title={x.issues.join(' ')}>
                              Review
                            </span>
                          )}
                        </div>
                        {check ? (
                          <>
                            <p>{line.text}</p>
                            <small>
                              d20 · {check.die} + {check.modifier} vs {check.difficulty} ·{' '}
                              {check.die + check.modifier >= check.difficulty ? 'Success' : 'Failure'}
                            </small>
                          </>
                        ) : (
                          <textarea
                            rows={1}
                            dir="auto"
                            aria-label={'Beat ' + (sc.beats.indexOf(line) + 1)}
                            value={line.text}
                            placeholder={line.kind === 'Disguise' ? 'Public name' : 'Start writing…'}
                            onFocus={() => select(line.id)}
                            onChange={(e) => edit({ text: e.target.value }, line)}
                          />
                        )}
                        {line.subtitle && <div className="subtitle">{line.subtitle}</div>}
                        {chosen &&
                          x.issues.map((i) => (
                            <p className="warn" key={i}>
                              {i}
                            </p>
                          ))}
                      </section>
                      {chosen && (
                        <div className="beatActions" onClick={(e) => e.stopPropagation()}>
                          <Icon title="Move up" disabled={idx === 0} onClick={() => move(-1)}>
                            <ArrowUp />
                          </Icon>
                          <Icon
                            title="Move down"
                            disabled={idx === sc.beats.length - 1}
                            onClick={() => move(1)}
                          >
                            <ArrowDown />
                          </Icon>
                          <Icon title="Delete beat" onClick={remove}>
                            <Trash2 />
                          </Icon>
                        </div>
                      )}
                    </article>
                  )
                })}
                <button className="add" onClick={() => open('Add beat')}>
                  <Plus />
                  Insert after beat {idx + 1}
                </button>
              </div>
            ) : (
              <>
                <div className="row lens">
                  <ScanEye />
                  <select
                    aria-label="Perspective"
                    value={pov}
                    onChange={(e) => {
                      as(e.target.value)
                      play(false)
                    }}
                  >
                    <option value="audience">Audience</option>
                    <option value="director">Director</option>
                    {c.cast.map((a) => (
                      <option value={a.id} key={a.id}>
                        {a.name}
                      </option>
                    ))}
                  </select>
                  <button className="btn" onClick={() => talk(c.cast.some((a) => a.id === pov) ? pov : '')}>
                    <MessageCircle />
                    Interview
                  </button>
                </div>
                {mode === 'Read' ? (
                  <section className="read">
                    {stage.map((x) => {
                      const item = projection(x, pov)!
                      return (
                        <button
                          key={x.beat.id}
                          onClick={() => select(x.beat.id)}
                          className={'beat ' + (x === m ? 'chosen' : '')}
                        >
                          <section>
                            <small>{item.name}</small>
                            <p>{item.text}</p>
                          </section>
                        </button>
                      )
                    })}
                    {!stage.length && <p>No visible lines in this scene.</p>}
                  </section>
                ) : (
                  <div className="rehearse">
                    <label className="row">
                      <input
                        type="checkbox"
                        checked={narrate}
                        onChange={(e) => {
                          aloud(e.target.checked)
                          voiceMsg('')
                        }}
                      />
                      Read aloud on device
                    </label>
                    {voiceError && <p>{voiceError}</p>}
                    <small>{v?.name ?? 'Outside this perspective'}</small>
                    <h2>{v?.text || '…'}</h2>
                    <div className="row">
                      <Icon title="Previous beat" disabled={!prior} onClick={() => prior && jump(prior)}>
                        <ChevronLeft />
                      </Icon>
                      <button className="btn primary" onClick={() => play(!playing)}>
                        {playing ? <Pause /> : <Play />}
                        {playing ? 'Pause' : 'Play'}
                      </button>
                      <Icon title="Next beat" disabled={!next} onClick={() => next && jump(next)}>
                        <ChevronRight />
                      </Icon>
                    </div>
                  </div>
                )}
              </>
            )}
          </div>
          {mode === 'Write' && (
            <div className="toolbar">
              <button className="btn primary" onClick={() => open('Add beat')}>
                <Plus />
                Add beat
              </button>
              <button className="btn" onClick={() => insert(beat())}>
                <Clapperboard />
                Action
              </button>
              <button
                className="btn"
                onClick={() =>
                  insert(
                    beat('', {
                      actor: room[0]?.id ?? '',
                      kind: 'Dialogue',
                      mode: 'Says',
                      language: room[0]?.languages[0] ?? '',
                    }),
                  )
                }
              >
                <MessageCircle />
                Dialogue
              </button>
              <button className="btn" onClick={() => insert(beat('', { kind: 'Sound' }))}>
                <Volume2 />
                Sound
              </button>
            </div>
          )}
        </main>
        <aside className="inspect">
          <Inspector
            languages={story.languages?.map((l) => l.name) ?? []}
            m={m}
            cut={c}
            all={rows}
            edit={edit}
            insert={insert}
            findClaims={() => open('Find claims')}
            world={() => open('World book')}
            talk={talk}
          />
        </aside>
      </div>
      <footer className={collapsed ? 'collapsed' : ''}>
        <div className="row transport">
          <Icon
            title="Return to start"
            onClick={() => {
              play(false)
              if (visible[0]) jump(visible[0])
            }}
          >
            <SkipBack />
          </Icon>
          <Icon title={playing ? 'Pause timeline' : 'Play timeline'} onClick={() => play(!playing)}>
            {playing ? <Pause /> : <Play />}
          </Icon>
          <strong>{clock(rows.slice(0, pos).reduce((t, x) => t + x.beat.seconds, 0))}</strong>
          <span>/ {clock(rows.reduce((t, x) => t + x.beat.seconds, 0))}</span>
          <small>Scene timeline</small>
          <button className="link" onClick={() => fold(!collapsed)}>
            {collapsed ? 'Show' : 'Hide'} tracks
            <ChevronDown />
          </button>
        </div>
        {!collapsed && (
          <div className="tracks">
            {['Action', 'Dialogue', 'Sound'].map((k, i) => (
              <div className="track" key={k}>
                <small>{k}</small>
                <div>
                  {stage.map((x) => {
                    const active =
                      i === 1
                        ? x.beat.kind === 'Dialogue'
                        : i === 2
                          ? x.beat.kind === 'Sound'
                          : !['Dialogue', 'Sound'].includes(x.beat.kind)
                    const color =
                      i === 1
                        ? (c.cast.find((a) => a.id === x.beat.actor)?.color ?? '#8ccccc')
                        : i === 0
                          ? '#af9bc9'
                          : '#8ab0dc'
                    const clip = mode === 'Write' ? x.publicName : projection(x, pov)?.name
                    return (
                      <button
                        key={x.beat.id}
                        aria-label={k + ' track beat ' + (sc.beats.indexOf(x.beat) + 1)}
                        className={x === m ? 'at' : ''}
                        style={{ flex: x.beat.seconds }}
                        onClick={() => jump(x)}
                      >
                        {active && (
                          <span style={{ color, background: color + '2b', borderColor: color + '66' }}>
                            {i === 1 ? clip : i === 2 ? '▏▎▍▍▎▏▍▏▎▍▍▎▏' : x.beat.kind}
                          </span>
                        )}
                      </button>
                    )
                  })}
                </div>
              </div>
            ))}
          </div>
        )}
      </footer>
      {panel && (
        <Modal
          title={panel}
          close={hide}
          wide={['Production', 'Story timelines', 'Interview', 'Library', 'World book', 'Export'].includes(
            panel,
          )}
        >
          {panel === 'Library' && (
            <Library
              books={books}
              open={(s) => {
                hist.current = fresh()
                persist([s, ...books.filter((x) => x.id !== s.id)])
                select(currentBeat(s).id)
                view('Write')
                as('audience')
                hide()
              }}
              remove={(id) => persist(books.filter((x) => x.id !== id))}
            />
          )}
          {panel === 'Project & cuts' && (
            <Cuts
              story={story}
              save={(s, name) => {
                if (name) {
                  const alt = cloneCut(active(s), name)
                  s = { ...s, active: alt.id, cuts: [...s.cuts, alt] }
                }
                publish(s)
                hide()
              }}
            />
          )}
          {panel === 'Performer' && artist && (
            <CastEditor
              cut={c}
              languages={story.languages?.map((l) => l.name) ?? []}
              person={artist}
              save={(a) => {
                patch(
                  c.cast.includes(artist)
                    ? { cast: c.cast.map((x) => (x === artist ? a : x)) }
                    : {
                        cast: [...c.cast, a],
                        scenes: c.scenes.map((x) => (x === sc ? { ...x, cast: [...x.cast, a.id] } : x)),
                      },
                )
                hide()
              }}
              remove={
                unused
                  ? () => {
                      patch({
                        cast: c.cast.filter((x) => x !== artist),
                        scenes: c.scenes.map((x) => ({
                          ...x,
                          cast: x.cast.filter((id) => id !== artist.id),
                        })),
                      })
                      hide()
                    }
                  : undefined
              }
            />
          )}
          {panel === 'Scene' && draft && (
            <SceneEditor
              scene={draft}
              cut={c}
              save={(s, i) => {
                const list = c.scenes.filter((x) => x !== draft)
                list.splice(i, 0, s)
                patch({ scenes: list })
                select(s.beats[0].id)
                hide()
              }}
              remove={
                c.scenes.includes(draft) && c.scenes.length > 1 && !linked(c, draft.id)
                  ? () => {
                      if (confirm('Remove scene from this cut?')) {
                        patch({ scenes: c.scenes.filter((x) => x !== draft) })
                        hide()
                      }
                    }
                  : undefined
              }
            />
          )}
          {panel === 'Find claims' && (
            <ClaimReview
              languages={story.languages?.map((l) => l.name) ?? []}
              cut={c}
              current={m}
              commit={(data) => {
                patch(data)
                hide()
              }}
            />
          )}
          {panel === 'World book' && (
            <World
              cut={c}
              rows={rows}
              commit={(facts) => {
                const before = new Map(c.facts.map((f) => [f.id, f]))
                const revised = new Set(
                  facts
                    .filter((f) => {
                      const old = before.get(f.id)
                      return (
                        old &&
                        (old.subject !== f.subject ||
                          old.predicate !== f.predicate ||
                          old.target !== f.target ||
                          old.source !== f.source ||
                          (['url', 'kind', 'excerpt', 'locator'] as const).some(
                            (key) => old.citation?.[key] !== f.citation?.[key],
                          ))
                      )
                    })
                    .map((f) => f.id),
                )
                const scenes = revised.size ? structuredClone(c.scenes) : c.scenes
                if (revised.size)
                  for (const line of scenes.flatMap(allBeats)) {
                    if (revised.has(line.fact)) {
                      line.reviewLink = true
                      delete line.grammar
                    }
                  }
                patch({ facts, scenes })
                hide()
              }}
              jump={jump}
            />
          )}
          {panel === 'Interview' && <Interview cut={c} m={m} all={rows} initial={guest} insert={insert} />}
          {panel === 'Production' && (
            <Production cut={c} sceneId={sc.id} beatId={b.id} save={patch} go={select} />
          )}
          {panel === 'Export' && <Export story={story} m={m} />}
          {panel === 'Story timelines' && (
            <Timeline
              story={story}
              select={(id) => {
                const row = rows.find((x) => x.beat.id === id)
                if (row) jump(row)
              }}
              change={(languages) => publish({ ...story, languages })}
            />
          )}
          {panel === 'Continuity' && <Report rows={rows} cut={c} jump={jump} />}
          {panel === 'Record a check' && (
            <Roll
              room={room}
              publicName={(a) =>
                historyAt(rows, m)
                  .filter((x) => x.beat.actor === a.id)
                  .at(-1)?.publicName ?? a.name
              }
              record={(line, f) => insert(line, '', f)}
            />
          )}
          {panel === 'Add beat' && (
            <div className="stack">
              <p>Insert immediately after beat {idx + 1}.</p>
              {room.map((a) => (
                <button
                  key={a.id}
                  className="btn"
                  onClick={() =>
                    insert(
                      beat('', {
                        actor: a.id,
                        kind: 'Dialogue',
                        language: a.languages[0] ?? '',
                        mode: 'Says',
                      }),
                    )
                  }
                >
                  <Portrait a={a} />
                  Dialogue · {a.name}
                </button>
              ))}
              {(['Action', 'Sound', 'Note', 'Disguise'] as const).map((k) => (
                <button
                  className="btn"
                  key={k}
                  onClick={() =>
                    insert(
                      beat('', {
                        kind: k,
                        actor: k === 'Disguise' ? (room[0]?.id ?? '') : '',
                        listeners: k === 'Disguise' ? [] : null,
                      }),
                    )
                  }
                >
                  {k}
                </button>
              ))}
            </div>
          )}
        </Modal>
      )}
    </div>
  )
}
