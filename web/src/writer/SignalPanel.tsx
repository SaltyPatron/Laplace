import { historyAt } from './perspective'
import { canPair, eligible, display, type Signal } from './signals'
import { label, type Beat, type Moment } from './story'

type Props = { m: Moment; all: Moment[]; edit: (delta: Partial<Beat>) => void }
export function SignalEditor({ m, all, edit }: Props) {
  const b = m.beat
  const s = b.signal
  if (!eligible(b)) return null
  if (!s)
    return (
      <button
        className="link"
        onClick={() => edit({ signal: { system: '', marks: ['', '', ''], example: '' } })}
      >
        Add a coded message
      </button>
    )
  const anchors = historyAt(all, m).filter((x) => x !== m && canPair(x))
  const patch = (change: Partial<Signal>) => edit({ signal: { ...s, ...change } })
  return (
    <div className="inset stack">
      <strong>Coded message</strong>
      <p>
        Use one sign for each part of a statement. Pair a demonstration with an earlier account, or leave it
        unpaired to test understanding.
      </p>
      <label>
        Sign system
        <input maxLength={512} value={s.system} onChange={(e) => patch({ system: e.target.value })} />
      </label>
      {s.marks.map((v, i) => (
        <label key={i}>
          {['Subject sign', 'Relation sign', 'Object sign'][i]}
          <input
            maxLength={512}
            value={v}
            onChange={(e) => {
              const marks: Signal['marks'] = [...s.marks]
              marks[i] = e.target.value
              patch({ marks })
            }}
          />
        </label>
      ))}
      <label>
        Demonstrates
        <select value={s.example} onChange={(e) => patch({ example: e.target.value })}>
          <option value="">No example · read from experience</option>
          {s.example && !anchors.some((x) => x.beat.id === s.example) && (
            <option value={s.example}>Earlier example unavailable</option>
          )}
          {anchors.map((x) => (
            <option value={x.beat.id} key={x.beat.id}>
              {x.scene.title} · {x.scene.beats.indexOf(x.beat) + 1} · {label(x.linked!)}
            </option>
          ))}
        </select>
      </label>
      <button className="link danger" onClick={() => edit({ signal: undefined })}>
        Remove coded message
      </button>
    </div>
  )
}
export function SignalProof({ m, all }: Pick<Props, 'm' | 'all'>) {
  const s = m.beat.signal!
  const title = (id: string) => {
    const x = all.find((x) => x.beat.id === id)!
    return x.scene.title + ' · beat ' + (x.scene.beats.indexOf(x.beat) + 1)
  }
  return (
    <div className="stack">
      <small>Draft reading · coded message</small>
      <strong>
        {s.system} · {display(s)}
      </strong>
      <p>
        This preview follows the current draft. For the recorded version, use Story timelines → Editions →
        Read signs from Laplace. Each person needs access to both parts of a demonstration. The same sign must
        have a single supported meaning in this system and channel.
      </p>
      {[...m.views]
        .filter(([, v]) => v.status !== 'Private')
        .map(([id, v]) => (
          <section className="inset stack" key={id}>
            <strong>
              {v.listener} · {v.status}
            </strong>
            {v.reading?.meaning && <p className="yes">{v.reading.meaning}</p>}
            {v.reading?.parts.map((links, i) => (
              <div key={i}>
                <b>{s.marks[i]}</b>
                {!links.length && <span className="warn"> · No witnessed match</span>}
                {links.map((x) => (
                  <p key={x.lesson + x.position}>
                    {' '}
                    → {x.term}
                    <br />
                    <small>
                      {title(x.example)} → {title(x.lesson)}
                    </small>
                  </p>
                ))}
              </div>
            ))}
          </section>
        ))}
    </div>
  )
}
