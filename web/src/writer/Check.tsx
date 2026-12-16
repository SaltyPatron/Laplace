import { useState } from 'react'
import { Dices } from 'lucide-react'
import { beat, fact, type Actor, type Beat, type Fact } from './story'
import { People } from './tools'

export function Check({
  room,
  publicName,
  record,
}: {
  room: Actor[]
  publicName: (a: Actor) => string
  record: (b: Beat, f: Fact) => void
}) {
  const [id, set] = useState(room[0]?.id ?? '')
  const [title, name] = useState('Perception')
  const [modifier, mod] = useState(0)
  const [difficulty, dc] = useState(12)
  const [success, pass] = useState('')
  const [failure, fail] = useState('')
  const [people, select] = useState(room.map((a) => a.id))
  if (!room.length) return <p>Add at least one performer to the scene first.</p>
  function roll() {
    const a = room.find((x) => x.id === id)!
    const buf = new Uint8Array(1)
    do {
      crypto.getRandomValues(buf)
    } while (buf[0] >= 240)
    const die = (buf[0] % 20) + 1
    const when = new Date().toISOString()
    const won = die + modifier >= difficulty
    const outcome = won ? success : failure
    const f: Fact = {
      ...fact(),
      category: 'Event',
      truth: 'True',
      subject: publicName(a),
      predicate: won ? 'passed' : 'failed',
      target: title,
      source: 'd20 · ' + when,
      question: 'Remember when ' + outcome + '?',
    }
    record(
      beat(outcome, {
        actor: id,
        listeners: people,
        fact: f.id,
        check: { title, modifier, difficulty, success, failure, die, when, person: a.name },
      }),
      f,
    )
  }
  return (
    <form
      className="stack"
      onSubmit={(e) => {
        e.preventDefault()
        roll()
      }}
    >
      <p>
        The GM sets both outcomes before rolling. The result becomes an event in this cut. Only selected
        witnesses and the performer remember it.
      </p>
      <label>
        Performer
        <select value={id} onChange={(e) => set(e.target.value)}>
          {room.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name}
            </option>
          ))}
        </select>
      </label>
      <label>
        Check
        <input required value={title} onChange={(e) => name(e.target.value)} />
      </label>
      <div className="grid2">
        <label>
          Modifier
          <input
            type="number"
            required
            min="-100"
            max="100"
            value={modifier}
            onChange={(e) => mod(+e.target.value)}
          />
        </label>
        <label>
          Difficulty
          <input
            type="number"
            required
            min="1"
            max="100"
            value={difficulty}
            onChange={(e) => dc(+e.target.value)}
          />
        </label>
      </div>
      <label>
        On success
        <input
          required
          placeholder="Marcos spots the loose stone."
          value={success}
          onChange={(e) => pass(e.target.value)}
        />
      </label>
      <label>
        On failure
        <input
          required
          placeholder="Marcos falls off the wall."
          value={failure}
          onChange={(e) => fail(e.target.value)}
        />
      </label>
      <small>Other witnesses</small>
      <People people={room.filter((a) => a.id !== id)} selected={people} change={select} />
      <button className="btn primary" disabled={!title.trim() || !success.trim() || !failure.trim()}>
        <Dices />
        Roll d20 & record
      </button>
    </form>
  )
}
