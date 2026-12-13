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
  const paths = orderedPaths(parent);
  if (!paths) throw new Error('The read does not identify the vertices of each parent path.');
  const matches = paths.map(path => ({tier:path.tier, hits: positions(path, childId)}))
    .filter(path => path.hits.length);
  if (!matches.length) throw new Error('The selected ID does not occur directly in the returned parent paths.');
  return matches;
}

export function orderedPaths(parent: Pick<ExploreEntityResponse,'physicalities'|'constituents'>) {
  if (parent.physicalities.length <= 1) {
    const p = parent.physicalities[0];
    return [{tier:p?.tier, length:p?.n_constituents, parts:parent.constituents}];
  }
  if (parent.physicalities.some(p => p.tier == null || !Array.isArray(p.vertices)) ||
      new Set(parent.physicalities.map(p => p.tier)).size !== parent.physicalities.length) return null;
  return parent.physicalities.map(p => ({tier:p.tier, length:p.n_constituents, parts:p.vertices!}));
}

function positions(path: {tier?:number|null; length?:number; parts:ExploreEntityResponse['constituents']}, childId:string) {
  const hits = [];
  let end = 0;
  for (const [i, part] of path.parts.entries()) {
    if (part.ordinal !== i + 1 || !Number.isSafeInteger(part.run_length) || part.run_length < 1)
      throw new Error('The parent returned an incomplete sequence.');
    const start = end + 1;
    end += part.run_length;
    if (!Number.isSafeInteger(end)) throw new Error('Sequence position exceeds exact browser precision.');
    if (part.child_id_hex.toLowerCase() === childId.toLowerCase()) hits.push({part, start, end});
  }
  if (path.tier != null && path.length !== end)
    throw new Error('Expanded runs disagree with the recorded path length.');
  return hits;
}
