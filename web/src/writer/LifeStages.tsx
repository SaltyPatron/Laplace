import { defaultStage, senses, methods, type Stage } from './perspective'
import type { Actor } from './story'

function Choices<T extends string>({
  title,
  options,
  selected,
  change,
}: {
  title: string
  options: readonly T[]
  selected: T[]
  change: (xs: T[]) => void
}) {
  return (
    <div className="stack" role="group" aria-label={title}>
      <small>{title}</small>
      <div className="wrap">
        {options.map((x) => (
          <button
            type="button"
            key={x}
            className="chip"
            aria-pressed={selected.includes(x)}
            onClick={() => change(selected.includes(x) ? selected.filter((v) => v !== x) : [...selected, x])}
          >
            {x}
          </button>
        ))}
      </div>
    </div>
  )
}
export function LifeStages({
  person,
  save,
  languages,
}: {
  person: Actor
  save: (a: Actor) => void
  languages: string[]
}) {
  const stages = person.stages ?? []
  const update = (stages: Stage[]) => save({ ...person, stages: stages.length ? stages : undefined })
  return (
    <details className="pathRow" open={!!person.stages}>
      <summary>Age, senses and communication</summary>
      <div className="stack">
        <p>
          Set a birth year and a story year on each scene. You can use 0 as the birth year and enter ages on
          the scenes. Each stage replaces the previous abilities from that age onward.
        </p>
        <label>
          Birth year
          <input
            type="number"
            step="1"
            required={!!stages.length}
            value={person.born ?? ''}
            onChange={(e) =>
              save({ ...person, born: e.target.value === '' ? undefined : e.target.valueAsNumber })
            }
          />
        </label>
        {stages.map((stage, i) => {
          const patch = (change: Partial<Stage>) =>
            update(stages.map((s, j) => (i === j ? { ...stage, ...change } : s)))
          return (
            <section key={i} className="stack inset">
              <label>
                {i ? 'From age' : 'At birth'}
                <input
                  type="number"
                  required
                  disabled={!i}
                  min={i ? stages[i - 1].age + 1 : 0}
                  max={i + 1 < stages.length ? stages[i + 1].age - 1 : undefined}
                  step={1}
                  value={Number.isNaN(stage.age) ? '' : stage.age}
                  onChange={(e) => patch({ age: e.target.valueAsNumber })}
                />
              </label>
              <Choices
                title="Senses available"
                options={senses}
                selected={stage.senses}
                change={(senses) => patch({ senses })}
              />
              <Choices
                title="Languages at this age"
                options={languages}
                selected={stage.languages}
                change={(languages) => patch({ languages })}
              />
              <Choices
                title="Can understand"
                options={methods}
                selected={stage.read}
                change={(read) => patch({ read })}
              />
              <Choices
                title="Can produce"
                options={methods}
                selected={stage.express}
                change={(express) => patch({ express })}
              />
              {(i > 0 || stages.length === 1) && (
                <button
                  type="button"
                  className="link danger"
                  onClick={() => update(stages.filter((_, j) => i !== j))}
                >
                  Remove stage
                </button>
              )}
            </section>
          )
        })}
        <button
          type="button"
          className="btn"
          onClick={() => {
            const last = stages.at(-1)
            update([...stages, last ? { ...last, age: last.age + 1 } : defaultStage(languages)])
          }}
        >
          {stages.length ? 'Add later stage' : 'Set abilities at birth'}
        </button>
      </div>
    </details>
  )
}
