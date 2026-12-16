import { delivery, encoded } from './perspective'
import type { Beat, Moment } from './story'

// A writer can pair a pattern with an earlier demonstrated relation. No
// dictionary, translations or successful readings are saved in the draft.
export type Signal = { system: string; marks: [string, string, string]; example: string }
export type Link = { term: string; lesson: string; example: string; position: number }
export type Reading = {
  state: 'Learned' | 'Decoded' | 'Unpaired' | 'Unknown' | 'Conflict' | 'Incomplete'
  parts: Link[][]
  meaning?: string
}
export const canPair = (m: Moment) =>
  !!m.linked &&
  !m.pending &&
  (m.beat.mode === 'Shows' || m.beat.mode === 'Says') &&
  m.linked.truth !== 'False' &&
  m.linked.citation?.kind !== 'Interpretation' &&
  [m.linked.subject, m.linked.predicate, m.linked.target].every((s) => s.trim())
export function eligible(b: Beat) {
  return (
    b.kind === 'Action' &&
    !b.actor &&
    !b.fact &&
    !b.requires &&
    !b.from &&
    !b.check &&
    !b.reviewLink &&
    !b.language &&
    !encoded(delivery(b)) &&
    b.mode === 'Shows'
  )
}
export function validSignal(b: Beat) {
  const s = b.signal
  return (
    s === undefined ||
    (!!s &&
      eligible(b) &&
      typeof s.example === 'string' &&
      Array.isArray(s.marks) &&
      s.marks.length === 3 &&
      [s.system, ...s.marks].every((x) => typeof x === 'string' && x.length <= 512 && !x.includes('\0')))
  )
}
export const complete = (s: Signal) => [s.system, ...s.marks].every((x) => x.trim())
export const display = (s: Signal) => s.marks.join(' · ')

// Local, cut-specific projection of the demonstrated pairs. A single
// observed association never confers fluency in the rest of a system.
export class SignalHistory {
  private links = new Map<string, Link[]>()
  observe(person: string, b: Beat, anchor: Moment | undefined): Reading {
    const s = b.signal!
    if (!complete(s)) return { state: 'Incomplete', parts: [] }
    const key = (mark: string) => JSON.stringify([person, delivery(b), s.system, mark])
    const grounded = !!anchor && canPair(anchor) && anchor.views.get(person)?.understands
    if (grounded) {
      const f = anchor.linked!
      const terms = [f.subject, f.predicate, f.target]
      for (const [position, mark] of s.marks.entries()) {
        const k = key(mark)
        this.links.set(k, [
          ...(this.links.get(k) ?? []),
          { position, term: terms[position], lesson: b.id, example: anchor.beat.id },
        ])
      }
    }
    const parts = s.marks.map((mark) => this.links.get(key(mark)) ?? [])
    if (parts.some((p) => new Set(p.map((x) => x.term)).size > 1)) return { state: 'Conflict', parts }
    if (parts.some((p) => !p.length)) return { state: s.example && !grounded ? 'Unpaired' : 'Unknown', parts }
    return { state: grounded ? 'Learned' : 'Decoded', parts, meaning: parts.map((p) => p[0].term).join(' ') }
  }
}
