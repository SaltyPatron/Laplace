import type { ExploreEntityResponse } from '../explore/types';

// Presentation of Native lp_m_full flags returned by laplace_trajectory_vertices.
// The position field is separate from both vertex ordinal and expanded sequence index.
const roles = ['unspecified', 'claim', 'record', 'tuple', 'metadata', 'holds', 'voice', 'dependence'];
export function vertexContext(flags: number) {
  if (!Number.isSafeInteger(flags) || flags < 0) return 'Vertex metadata unavailable';
  const lane = BigInt(flags);
  const role = roles[Number((lane >> 30n) & 7n)];
  const position = Number((lane >> 35n) & 262143n);
  return `role ${role} · recorded position ${position === 0 ? 'unspecified' : position === 262143 ? '262143 or higher' : position}`;
}

export function occurrences(parent: ExploreEntityResponse, childId: string) {
  if (!parent.exists) throw new Error('The parent has no recorded path.');
  if (parent.physicalities.length > 1)
    throw new Error('Several physicalities were returned without a per-vertex path ID. Positions cannot be assigned reliably.');
  const hits = [];
  let end = 0;
  for (const [i, part] of parent.constituents.entries()) {
    if (part.ordinal !== i + 1 || !Number.isSafeInteger(part.run_length) || part.run_length < 1)
      throw new Error('The parent returned an incomplete sequence.');
    const start = end + 1;
    end += part.run_length;
    if (!Number.isSafeInteger(end)) throw new Error('Sequence position exceeds exact browser precision.');
    if (part.child_id_hex.toLowerCase() === childId.toLowerCase()) hits.push({part, start, end});
  }
  if (!hits.length) throw new Error('The selected ID does not occur directly in the returned parent path.');
  const single = parent.physicalities.length === 1 ? parent.physicalities[0] : undefined;
  if (single?.tier != null && single.n_constituents !== end)
    throw new Error('Expanded runs disagree with the recorded path length.');
  return { hits, tier: single?.tier, parentId: parent.id_hex };
}
