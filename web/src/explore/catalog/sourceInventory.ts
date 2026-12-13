import type { ExploreSourceRow } from '../types';

export const sourceIdentity = (source: ExploreSourceRow) => source.id_hex ?? source.key;

// Older servers omit record IDs. Never infer a shared record from a display name.
export function sourceInventory(rows: ExploreSourceRow[]) {
  const groups = new Map<string, ExploreSourceRow[]>();
  for (const row of rows) {
    const id = row.record_id_hex ? 'record:' + row.record_id_hex : 'registration:' + sourceIdentity(row);
    const group = groups.get(id);
    if (group) group.push(row);
    else groups.set(id, [row]);
  }
  return Array.from(groups.values());
}
