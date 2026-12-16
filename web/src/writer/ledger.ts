import type { Cut } from './story'
import type { DeltaDto } from './studioTransfer'

// Reconstruct the director's state from authored changes only. No generated
// backstory and no transfer into the cast's dialogue evidence.
export function ledger(c: Cut, tick: number) {
  const location = new Map<string, string>()
  const status = new Map<string, string>()
  const facts = new Map<string, Set<string>>()
  const owner = new Map<string, string>()
  const planted = new Set<string>(),
    paid = new Set<string>()
  const order = c.scenes
    .map((sc, i) => ({ sc, start: sc.session?.startTick ?? i, order: sc.session?.orderIndex ?? i }))
    .filter((x) => x.start <= tick)
    .sort((a, b) => a.order - b.order)
  const events: { d: DeltaDto; sc: Cut['scenes'][number] }[] = []
  const issues: string[] = []
  for (const { sc } of order) {
    const s = sc.session
    if (!s) continue
    if (s.settingEntityId)
      for (const id of new Set([...sc.cast, ...s.participants.map((x) => x.storyEntityId)]))
        location.set(id, s.settingEntityId)
    const changes = s.deltas
      .filter((d) => d.sceneTakeId === s.activeTakeId)
      .sort((a, b) => a.orderIndex - b.orderIndex)
    for (const d of changes) {
      events.push({ d, sc })
      const id = d.subjectEntityId,
        to = d.targetEntityId
      const warn = (message: string) => issues.push(sc.title + ' · ' + message)
      switch (d.deltaKind) {
        case 'MovedTo':
          if (to) location.set(id, to)
          else location.delete(id)
          break
        case 'LearnedFact':
          if (!to) {
            warn('Missing fact learned.')
            break
          }
          if (!facts.has(id)) facts.set(id, new Set())
          facts.get(id)!.add(to)
          break
        case 'ForgotFact':
          if (!to || !facts.get(id)?.delete(to)) warn('No earlier record of learning this fact.')
          break
        case 'AcquiredElement':
          if (to) owner.set(to, id)
          else warn('Missing item acquired.')
          break
        case 'LostElement':
          if (to && owner.get(to) === id) owner.delete(to)
          else warn('No earlier record of holding this item.')
          break
        case 'StatusChanged':
          status.set(id, d.payload)
          break
        case 'MotifPlanted':
          planted.add(to ?? id)
          break
        case 'MotifPaidOff':
          if (!planted.has(to ?? id)) warn('Motif resolved before it was introduced.')
          paid.add(to ?? id)
          break
      }
    }
  }
  return { events, issues, location, status, facts, owner, planted, paid, order: order.at(-1)?.order }
}
