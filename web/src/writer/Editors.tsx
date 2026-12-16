import { LifeStages } from './LifeStages'
import { LanguageOptions } from './Choices'
import { useState } from 'react'
import { ArrowDown, ArrowUp, Check, GitBranch, Plus, Trash2 } from 'lucide-react'
import {
  categories,
  sourceKinds,
  sourceUrl,
  type Citation,
  colors,
  fact,
  formats,
  label,
  type Actor,
  type Scene,
  type Story,
  type Cut,
  type Fact,
  type Moment,
} from './story'
import { Icon, People } from './tools'
export function CastEditor({
  cut,
  languages,
  person,
  save,
  remove,
}: {
  cut: Cut
  languages: string[]
  person: Actor
  save: (a: Actor) => void
  remove?: () => void
}) {
  const [a, set] = useState(person)
  const [addLanguage, enter] = useState('')
  const [language, type] = useState(a.languages.join(', '))
  const labels = Array.from(
    new Set(
      language
        .split(',')
        .map((x) => x.trim())
        .filter(Boolean),
    ),
  )
  return (
    <form
      className="stack"
      onSubmit={(e) => {
        e.preventDefault()
        save({
          ...a,
          name: a.name.trim(),
          languages: labels,
          ...(a.stages
            ? {
                stages: a.stages.map((s) => ({
                  ...s,
                  languages: s.languages.filter((l) => labels.includes(l)),
                })),
              }
            : {}),
        })
      }}
    >
      <div className="grid2">
        <label>
          True name
          <input required value={a.name} onChange={(e) => set({ ...a, name: e.target.value })} />
        </label>
        <label>
          Role
          <input value={a.role} onChange={(e) => set({ ...a, role: e.target.value })} />
        </label>
      </div>
      <label>
        Languages understood · comma separated
        <input value={language} onChange={(e) => type(e.target.value)} />
      </label>
      <label>
        Find a language
        <input list="castLanguages" value={addLanguage} onChange={(e) => enter(e.target.value)} />
        <LanguageOptions id="castLanguages" query={addLanguage} extra={languages} />
      </label>
      <button
        type="button"
        className="link"
        disabled={!addLanguage.trim()}
        onClick={() => {
          type([language, addLanguage.trim()].filter(Boolean).join(', '))
          enter('')
        }}
      >
        Add language to performer
      </button>
      <LifeStages person={a} save={set} languages={labels} />
      <div className="grid2">
        <label>
          Parent
          <select
            value={a.link?.parentEntityId ?? ''}
            onChange={(e) => set({ ...a, link: { ...a.link, parentEntityId: e.target.value || null } })}
          >
            <option value="">None</option>
            {[...cut.cast, ...(cut.production?.entities ?? [])]
              .filter((x) => x.id !== a.id)
              .map((x) => (
                <option key={x.id} value={x.id}>
                  {x.name}
                </option>
              ))}
          </select>
        </label>
        <label>
          Type
          <input
            value={a.link?.ontologicalType ?? ''}
            onChange={(e) => set({ ...a, link: { ...a.link, ontologicalType: e.target.value } })}
          />
        </label>
      </div>
      <label>
        Backstory · director only
        <textarea rows={4} value={a.bio} onChange={(e) => set({ ...a, bio: e.target.value })} />
      </label>
      <label>
        Performance notes
        <input value={a.voice} onChange={(e) => set({ ...a, voice: e.target.value })} />
      </label>
      <p>
        Use the world book to give this performer specific knowledge. Use a disguise beat to change their
        public name.
      </p>
      <div className="wrap">
        {colors.map((c) => (
          <button
            type="button"
            aria-label={c}
            key={c}
            className="icon"
            style={{ background: c, color: '#16171a' }}
            onClick={() => set({ ...a, color: c })}
          >
            {a.color === c && <Check />}
          </button>
        ))}
      </div>
      <button className="btn primary" disabled={!a.name.trim()}>
        Save performer
      </button>
      {remove && (
        <button type="button" className="link danger" onClick={remove}>
          Remove unused performer
        </button>
      )}
    </form>
  )
}
export function SceneEditor({
  scene,
  cut,
  save,
  remove,
}: {
  scene: Scene
  cut: Cut
  save: (s: Scene, i: number) => void
  remove?: () => void
}) {
  const [s, set] = useState(scene)
  const [index, move] = useState(
    cut.scenes.indexOf(scene) < 0 ? cut.scenes.length : cut.scenes.indexOf(scene),
  )
  return (
    <form
      className="stack"
      onSubmit={(e) => {
        e.preventDefault()
        save(s, index)
      }}
    >
      <label>
        Title
        <input required value={s.title} onChange={(e) => set({ ...s, title: e.target.value })} />
      </label>
      <label>
        Heading or date
        <input
          value={s.slug}
          placeholder="INT. RECORDS HALL — NIGHT"
          onChange={(e) => set({ ...s, slug: e.target.value })}
        />
      </label>
      <label>
        Story year
        <input
          type="number"
          step={1}
          placeholder="Use script order"
          value={s.year ?? ''}
          onChange={(e) => set({ ...s, year: e.target.value === '' ? undefined : e.target.valueAsNumber })}
        />
      </label>
      <p>
        Characters remember events in story time. Scenes in the same year follow script order. In a dated cut,
        undated scenes keep their own memories.
      </p>
      <small>Present in this scene</small>
      <People people={cut.cast} selected={s.cast} change={(cast) => set({ ...s, cast })} />
      <div className="row">
        <span>Scene {index + 1}</span>
        <Icon title="Move earlier" disabled={!index} onClick={() => move(index - 1)}>
          <ArrowUp />
        </Icon>
        <Icon
          title="Move later"
          disabled={index >= (remove ? cut.scenes.length - 1 : cut.scenes.length)}
          onClick={() => move(index + 1)}
        >
          <ArrowDown />
        </Icon>
      </div>
      <button className="btn primary" disabled={!s.title.trim()}>
        Save scene
      </button>
      {remove && (
        <button type="button" className="link danger" onClick={remove}>
          <Trash2 />
          Remove scene
        </button>
      )}
    </form>
  )
}
export function Cuts({ story, save }: { story: Story; save: (s: Story, fork?: string) => void }) {
  const [s, set] = useState(story)
  const [name, type] = useState('')
  return (
    <form
      className="stack"
      onSubmit={(e) => {
        e.preventDefault()
        save(s, name.trim())
      }}
    >
      <div className="grid2">
        <label>
          Title
          <input required value={s.title} onChange={(e) => set({ ...s, title: e.target.value })} />
        </label>
        <label>
          Format
          <select value={s.format} onChange={(e) => set({ ...s, format: e.target.value })}>
            {formats.map((f) => (
              <option key={f}>{f}</option>
            ))}
          </select>
        </label>
      </div>
      <label>
        Premise
        <textarea rows={2} value={s.premise} onChange={(e) => set({ ...s, premise: e.target.value })} />
      </label>
      <small>Choose a cut</small>
      {s.cuts.map((c) => (
        <div className="row" key={c.id}>
          <button
            className="chip"
            type="button"
            aria-label={'Select cut ' + c.name}
            aria-pressed={s.active === c.id}
            onClick={() => set({ ...s, active: c.id })}
          >
            {s.active === c.id ? <Check /> : <GitBranch />}
          </button>
          <input
            aria-label="Cut name"
            required
            value={c.name}
            onChange={(e) =>
              set({ ...s, cuts: s.cuts.map((x) => (x === c ? { ...x, name: e.target.value } : x)) })
            }
          />
          <Icon
            title="Remove cut"
            disabled={c.id === s.active}
            onClick={() => set({ ...s, cuts: s.cuts.filter((x) => x !== c) })}
          >
            <Trash2 />
          </Icon>
        </div>
      ))}
      <label>
        Fork selected cut
        <input placeholder="Optional new cut name" value={name} onChange={(e) => type(e.target.value)} />
      </label>
      <p>Each cut keeps its own cast, scenes, knowledge and world book.</p>
      <button className="btn primary">{name.trim() ? 'Fork cut' : 'Open selected cut'}</button>
    </form>
  )
}
export function World({
  cut,
  rows,
  commit,
  jump,
}: {
  cut: Cut
  rows: Moment[]
  commit: (facts: Fact[]) => void
  jump: (m: Moment) => void
}) {
  const [f, set] = useState(cut.facts[0] ?? fact())
  const cite = (citation: Citation) =>
    set(
      citation.kind === 'Question'
        ? { ...f, citation, truth: 'Open', known: [], answer: '' }
        : { ...f, citation },
    )
  const linked = rows.filter((x) => x.beat.fact === f.id || x.beat.requires === f.id)
  const roots = new Set(
    linked
      .filter((x) => x.beat.fact === f.id && x.beat.kind === 'Dialogue' && x.beat.mode !== 'Retells')
      .map((x) => x.beat.actor),
  )
  const [q, find] = useState('')
  return (
    <div className="interview">
      <section className="stack">
        <input placeholder="Search world book" value={q} onChange={(e) => find(e.target.value)} />
        <button className="btn" onClick={() => set(fact())}>
          <Plus />
          New entry
        </button>
        {cut.facts
          .filter((x) => (label(x) + ' ' + x.category).toLocaleLowerCase().includes(q.toLocaleLowerCase()))
          .map((x) => (
            <button className="pick" key={x.id} aria-pressed={x.id === f.id} onClick={() => set(x)}>
              <span>
                {x.category} · {x.truth === 'Open' ? 'Unverified' : x.truth}
              </span>
              {label(x)}
            </button>
          ))}
      </section>
      <form
        className="stack"
        onSubmit={(e) => {
          e.preventDefault()
          commit(
            cut.facts.some((x) => x.id === f.id)
              ? cut.facts.map((x) => (x.id === f.id ? f : x))
              : [...cut.facts, f],
          )
        }}
      >
        <div className="grid2">
          <label>
            Category
            <select value={f.category} onChange={(e) => set({ ...f, category: e.target.value })}>
              {categories.map((k) => (
                <option key={k}>{k}</option>
              ))}
            </select>
          </label>
          <label>
            World status
            <select
              disabled={f.citation?.kind === 'Question'}
              value={f.truth}
              onChange={(e) =>
                set({
                  ...f,
                  truth: e.target.value as Fact['truth'],
                  known: e.target.value === 'Open' ? [] : f.known,
                })
              }
            >
              <option value="Open">Unverified</option>
              <option value="True">Established</option>
              <option value="False">Refuted</option>
            </select>
          </label>
        </div>
        {(['subject', 'predicate', 'target', 'source', 'question'] as const).map((k, i) => (
          <label key={k}>
            {['Subject', 'Relation', 'Object', 'Source or citation', 'Interview question'][i]}
            <input
              required={i < 3}
              maxLength={512}
              value={f[k] ?? ''}
              onChange={(e) => set({ ...f, [k]: e.target.value })}
            />
          </label>
        ))}
        {f.citation ? (
          <section className="stack">
            <label>
              Evidence type
              <select
                value={f.citation.kind}
                onChange={(e) => cite({ ...f.citation!, kind: e.target.value as Citation['kind'] })}
              >
                {sourceKinds.map((k) => (
                  <option key={k}>{k}</option>
                ))}
              </select>
            </label>
            {(['url', 'locator', 'excerpt'] as const).map((k, i) => (
              <label key={k}>
                {['Source link (HTTPS)', 'Page, section or date', 'Exact excerpt'][i]}
                <input
                  type={k === 'url' ? 'url' : 'text'}
                  maxLength={2048}
                  value={f.citation![k]}
                  ref={(el) => {
                    if (el && k === 'url')
                      el.setCustomValidity(
                        el.value && !sourceUrl(el.value) ? 'Use an HTTPS source without login details.' : '',
                      )
                  }}
                  onChange={(e) => cite({ ...f.citation!, [k]: e.target.value })}
                />
              </label>
            ))}
            <button type="button" className="link" onClick={() => set({ ...f, citation: undefined })}>
              Remove citation details
            </button>
          </section>
        ) : (
          <button
            type="button"
            className="link"
            onClick={() => cite({ kind: 'Record', url: '', locator: '', excerpt: '' })}
          >
            Add citation details
          </button>
        )}
        {f.truth !== 'Open' && (
          <>
            <label>
              Background known from year
              <input
                type="number"
                step="1"
                placeholder="From the beginning"
                value={f.since ?? ''}
                onChange={(e) =>
                  set({ ...f, since: e.target.value === '' ? undefined : e.target.valueAsNumber })
                }
              />
            </label>
            <small>Who knows this background</small>
            <People people={cut.cast} selected={f.known} change={(known) => set({ ...f, known })} />
            {f.known.length === 1 && (
              <label>
                In-character answer
                <textarea
                  rows={2}
                  value={f.answer ?? ''}
                  onChange={(e) => set({ ...f, answer: e.target.value })}
                />
              </label>
            )}
          </>
        )}
        <button className="btn primary">Save entry</button>
        {linked.length > 0 ? (
          <>
            <small>
              {roots.size} originating speakers · {linked.length} linked beats
            </small>
            {linked.map((x) => (
              <button className="pick" type="button" key={x.beat.id} onClick={() => jump(x)}>
                <span>
                  {x.scene.title} · {x.publicName} · {x.beat.mode}
                </span>
                {x.beat.text}
              </button>
            ))}
          </>
        ) : (
          cut.facts.some((x) => x.id === f.id) && (
            <button
              type="button"
              className="link danger"
              onClick={() => commit(cut.facts.filter((x) => x.id !== f.id))}
            >
              Remove unused entry
            </button>
          )
        )}
      </form>
    </div>
  )
}
