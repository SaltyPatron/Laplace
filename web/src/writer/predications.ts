import { writerRequest } from '@writer-host'
import { fact, uid, type Beat, type Cut, type Fact } from './story'

export type Grammar = {
  declaredNames?: string[]
  passage: string
  relation: string
  witness: string
  context: string
  evidence: string[]
  example: string | null
}
type Response = {
  declaredNames: string[]
  sentence: number
  passage: string
  disposition: string
  witness: string
  subject: string | null
  predicate: string | null
  target: string | null
  relation: string | null
  context: string | null
  evidence: string[]
  example: string | null
}
export type Candidate = Grammar & { subject: string; predicate: string; target: string }
export type Sentence = { passage: string; proposals: Candidate[]; reasons: string[] }
export function validGrammar(g: Grammar | undefined) {
  if (g === undefined) return true
  const id = (s: string) => typeof s === 'string' && /^[a-f0-9]{32}$/.test(s)
  return (
    !!g &&
    typeof g.passage === 'string' &&
    !!g.passage.trim() &&
    (g.example === null || typeof g.example === 'string') &&
    [g.relation, g.witness, g.context].every(id) &&
    Array.isArray(g.evidence) &&
    (!g.declaredNames ||
      (Array.isArray(g.declaredNames) &&
        g.declaredNames.length <= 2 &&
        g.declaredNames.every((n) => typeof n === 'string' && n.length > 0 && g.passage.includes(n)))) &&
    g.evidence.length + (g.declaredNames?.length ?? 0) >= 6 &&
    g.evidence.every(id)
  )
}
export function available(b: Beat) {
  return (
    (b.kind === 'Action' || b.kind === 'Dialogue') &&
    b.text.trim() &&
    !b.signal &&
    !b.fact &&
    !b.from &&
    !b.check &&
    !b.reviewLink &&
    !b.grammar &&
    (b.mode === 'Shows' || b.mode === 'Says')
  )
}
export async function analyze(text: string, names: string[], signal: AbortSignal): Promise<Sentence[]> {
  const rows = await writerRequest<Response[]>('/predications', {
    method: 'POST',
    body: JSON.stringify({ text, names }),
    signal,
  })
  const parts: Sentence[] = []
  for (const r of rows) {
    if (r.sentence === parts.length + 1) parts.push({ passage: r.passage, proposals: [], reasons: [] })
    const part = parts[r.sentence - 1]
    if (!part || part.passage !== r.passage) throw Error('Sentence boundaries disagree.')
    if (r.disposition !== 'Candidate') {
      part.reasons.push(r.disposition)
      continue
    }
    const { subject, predicate, target, context, relation, passage, witness, evidence, example } = r
    if (!subject || !predicate || !target || !context || !relation)
      throw Error('Incomplete grammatical evidence.')
    const candidate = {
      declaredNames: r.declaredNames,
      subject,
      predicate,
      target,
      context,
      relation,
      passage,
      witness,
      evidence,
      example,
    }
    if (!validGrammar(candidate)) throw Error('Missing grammatical evidence.')
    part.proposals.push(candidate)
  }
  if (parts.map((x) => x.passage).join('') !== text)
    throw Error('The analysis did not preserve the original text.')
  return parts
}
export type Selection = { text: string; parts: Sentence[]; choices: Map<number, Candidate> }

export function canDivide(b: Beat, parts: Sentence[]) {
  return (
    parts.length <= b.seconds && !b.origin && !b.subtitle && !b.cue && !b.readings?.length && !b.inspiration
  )
}

// Apply the author's selection atomically. Existing accounts, other takes,
// private recipients and unselected sentences survive the review.
export function applyReadings(c: Cut, selected: Map<string, Selection>) {
  const facts: Fact[] = [...c.facts]
  const scenes = c.scenes.map((sc) => ({
    ...sc,
    beats: sc.beats.flatMap((b) => {
      const item = selected.get(b.id)
      if (!item?.choices.size) return [b]
      const { parts, choices } = item
      if (!available(b) || item.text !== b.text || parts.map((x) => x.passage).join('') !== b.text)
        throw Error('This beat changed. Review the new text first.')
      const attach = (line: Beat, chosen?: Candidate): Beat => {
        if (!chosen) return line
        const { subject, predicate, target, ...grammar } = chosen
        const entry = { ...fact(), subject, predicate, target, source: sc.title }
        facts.push(entry)
        return { ...line, fact: entry.id, mode: b.kind === 'Dialogue' ? 'Says' : 'Shows', grammar }
      }
      if (choices.size === 1) return [attach(b, Array.from(choices.values())[0])]
      if (!canDivide(b, parts))
        throw Error('Keep a single reading for a beat with timing or production metadata.')
      return parts.map((p, i) =>
        attach(
          {
            ...b,
            id: i ? uid() : b.id,
            text: p.passage,
            newConversation: i ? false : b.newConversation,
            seconds: Math.floor(b.seconds / parts.length) + (i < b.seconds % parts.length ? 1 : 0),
          },
          choices.get(i),
        ),
      )
    }),
  }))
  return { scenes, facts }
}
