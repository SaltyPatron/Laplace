import { Link } from 'react-router-dom';
import { Muted, ReadStatus, useReadResource } from '@ui';
import { gameOpeningsBatch, gameOpeningsBatchByLines, mostSpecific, positionOpenings, type OpeningLine } from './api';
import styles from './Openings.module.css';

const plyText = (opening: OpeningLine): string | null => {
  if (opening.plies != null) return `${opening.plies} ${opening.plies === 1 ? 'ply' : 'plies'}`;
  return opening.system ? 'system setup' : null;
};

const openingKey = (opening: OpeningLine, index: number) =>
  opening.line ?? `${opening.system ? 'sys:' : ''}${opening.eco ?? ''}:${opening.name ?? index}`;

/** One named opening: ECO, name and optional partial-board system badge; links to its recorded line entity when present. */
export function OpeningName({ opening }: { opening: OpeningLine }) {
  const inner = (
    <span className={styles.name}>
      {opening.eco ? <abbr className={styles.eco} title="Encyclopaedia of Chess Openings code">{opening.eco}</abbr> : null}
      <span>{opening.name ?? opening.eco ?? 'Unnamed opening'}</span>
      {opening.system ? (
        <span className={styles.systemBadge} title="Partial-board opening system (calculated from piece-square setup)">
          System
        </span>
      ) : null}
    </span>
  );
  return opening.line ? <Link to={`/explore/entity/${opening.line}`}>{inner}</Link> : inner;
}

/**
 * The named openings a position belongs to, most specific first. Broader lines that also
 * hold it follow, so a transposition shows every line the position sits on.
 */
export function OpeningList({ openings, emptyText }: { openings: OpeningLine[]; emptyText: string }) {
  if (openings.length === 0) return <Muted>{emptyText}</Muted>;
  const specific = mostSpecific(openings)!;
  const broader = openings.slice(0, -1).reverse();
  const specificMeta = plyText(specific);
  return (
    <div className={styles.list}>
      <p className={styles.primary}>
        <OpeningName opening={specific} />
        {specificMeta ? <> <Muted>{specificMeta}</Muted></> : null}
      </p>
      {broader.length > 0 && (
        <ul className={styles.broader} aria-label="Broader openings containing this position">
          {broader.map((opening, idx) => {
            const meta = plyText(opening);
            return (
              <li key={openingKey(opening, idx)}>
                <OpeningName opening={opening} />
                {meta ? <> <Muted>{meta}</Muted></> : null}
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}

/**
 * The deepest named opening of each game on a list page, from one batched read.
 * Queries recorded trajectories directly by their 32-hex `line` ID (zero PGN re-parsing),
 * falling back to `movetext` only when a row has no `line` ID.
 */
export function useDeepestOpenings(games: { id: string; line?: string | null; movetext?: string | null }[] | null) {
  const byLine = (games ?? []).filter((game) => !!game.line && /^[0-9a-f]{32}$/i.test(game.line));
  const byPgn = (games ?? []).filter((game) => (!game.line || !/^[0-9a-f]{32}$/i.test(game.line)) && !!game.movetext);
  const readable = [...byLine, ...byPgn];
  const read = useReadResource({
    key: JSON.stringify(['chess-deepest-openings', byLine.map((g) => g.line), byPgn.map((g) => g.id)]),
    enabled: readable.length > 0,
    read: async (signal) => {
      const [lineRes, pgnRes] = await Promise.all([
        byLine.length > 0 ? gameOpeningsBatchByLines(byLine.map((g) => g.line!), signal) : Promise.resolve([]),
        byPgn.length > 0 ? gameOpeningsBatch(byPgn.map((g) => g.movetext!), signal) : Promise.resolve([]),
      ]);
      return [...lineRes, ...pgnRes];
    },
  });
  const byId = new Map<string, OpeningLine | null>();
  read.data?.forEach((result, index) => byId.set(readable[index].id, result.deepest));
  return { byId, read, readable: new Set(readable.map((game) => game.id)) };
}

/** A list cell: the game's deepest named opening, or why there is none. */
export function DeepestOpeningCell({ id, openings }: { id: string; openings: ReturnType<typeof useDeepestOpenings> }) {
  if (!openings.readable.has(id)) return <Muted>no recorded line</Muted>;
  if (openings.read.error) return <Muted>unavailable</Muted>;
  if (!openings.byId.has(id)) return <Muted>reading…</Muted>;
  const deepest = openings.byId.get(id);
  return deepest ? <OpeningName opening={deepest} /> : <Muted>no named line</Muted>;
}

/** The openings of the position on a board, read by FEN from the substrate. */
export function PositionOpenings({ fen }: { fen: string }) {
  const read = useReadResource({ key: JSON.stringify(['chess-position-openings', fen]), read: (signal) => positionOpenings(fen, signal) });
  return (
    <section className={styles.panel} aria-label="Openings of this position">
      <h3 className={styles.heading}>Opening</h3>
      <ReadStatus label="Openings" resource={read} />
      {read.data && (
        <>
          <OpeningList openings={read.data.openings} emptyText="No named opening contains this position." />
          <Muted className={styles.games}>
            {(() => {
              const bookLines = read.data.book_lines ?? read.data.openings.filter((o) => !o.system).length;
              const systemCount = read.data.openings.filter((o) => o.system).length;
              const parts: string[] = [];
              if (bookLines > 0) parts.push(`${bookLines.toLocaleString()} opening-book ${bookLines === 1 ? 'line' : 'lines'}`);
              if (systemCount > 0) parts.push(`${systemCount} partial-board ${systemCount === 1 ? 'system' : 'systems'}`);
              const note = parts.length > 0 ? ` (${parts.join(', ')})` : '';
              return read.data.games === 0
                ? `No recorded game reached it.${note}`
                : `Reached in ${read.data.games.toLocaleString()} recorded ${read.data.games === 1 ? 'game' : 'games'}.${note}`;
            })()}
          </Muted>
        </>
      )}
    </section>
  );
}
