/** Presentation over a single returned native walk. An edge must already be
 * a projected consensus relation to appear in a reading. No new links are
 * inferred from a shared label, containment or a common witness. */
export const readings = {
  all: 'All links',
  consensus: 'Consensus only',
  signatures: 'Signatures and imports',
  manuscript: 'Manuscript references',
} as const;
export type Reading = keyof typeof readings;

const signatures = new Set([
  'declaration signature', 'declared identifier', 'declares constructor',
  'declared namespace', 'declared section', 'imported module',
]);
const manuscript = new Set([
  'defines label', 'references label', 'cites', 'bibliography key',
  'bibliography label', 'formula', 'theorem title', 'environment options',
  'section heading', 'link destination', 'link text',
]);

export function graphReading(value: string | null): Reading {
  if (value && Object.hasOwn(readings, value)) return value as Reading;
  return 'all';
}

export function inReading(edge: { kind?: string | null; type: string }, reading: Reading) {
  if (reading === 'all') return true;
  if (edge.kind !== 'consensus') return false;
  if (reading === 'consensus') return true;
  if (reading === 'manuscript') return manuscript.has(edge.type);
  return signatures.has(edge.type) || manuscript.has(edge.type);
}
