import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { WorldLink as Link } from '../../world/WorldLink';
import { Button, Muted, Range, SegmentedControl, UnstyledButton } from '@ui';
import { Board } from '../play/Board';
import { clockSeconds } from './api';
import type { ChessGameResponse } from './types';
import styles from './ChessDb.module.css';
import layout from './GameBoard.module.css';
import { OpeningList } from '../openings/Openings';
import type { OpeningLine } from '../openings/api';

/** Playback speeds. "clock" replays the recorded think times; the rest are fixed intervals. */
type Speed = 'clock' | 'fast' | 'normal' | 'slow';

const FIXED_MS: Record<Exclude<Speed, 'clock'>, number> = { fast: 250, normal: 700, slow: 1500 };

const SPEED_LABELS = ['Real time', 'Slow', 'Normal', 'Fast'] as const;
const LABEL_OF: Record<Speed, string> = { clock: 'Real time', slow: 'Slow', normal: 'Normal', fast: 'Fast' };
const SPEED_OF: Record<string, Speed> = { 'Real time': 'clock', Slow: 'slow', Normal: 'normal', Fast: 'fast' };

/** Ceiling on one real-time wait; the recorded clock reading is still shown in full. */
const MAX_REALTIME_MS = 6000;

/** The board a game starts from when its record names no other. */
const START_FEN = 'rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1';

function mmss(seconds: number | null | undefined): string {
  if (seconds == null) return '—';
  const s = Math.max(0, Math.round(seconds));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

/**
 * Keep one move button visible inside the move-list viewport without asking the
 * browser to reveal it through every scrollable ancestor. Element.scrollIntoView
 * also scrolls the page, so autoplay/keyboard stepping could pull a user who had
 * deliberately scrolled elsewhere back to the chess replay on every new ply.
 */
function keepMoveVisible(list: HTMLOListElement, active: HTMLElement) {
  const listBox = list.getBoundingClientRect();
  const activeBox = active.getBoundingClientRect();

  if (activeBox.top < listBox.top) {
    list.scrollTop -= listBox.top - activeBox.top;
  } else if (activeBox.bottom > listBox.bottom) {
    list.scrollTop += activeBox.bottom - listBox.bottom;
  }
}

/**
 * How long to wait before the ply at `i` appears — the time its mover actually spent,
 * recovered by diffing that side's own consecutive clock readings. A player's clock only
 * runs on their own turn, so the previous reading for the SAME side is two plies back;
 * diffing against the opponent's reading would attribute their think to this move.
 * Increments make a diff negative, which is real and simply means no wait.
 */
function realtimeGapMs(clocks: (number | null)[], i: number): number {
  const here = clocks[i];
  const prevSameSide = clocks[i - 2];
  if (here == null || prevSameSide == null) return FIXED_MS.normal;
  return Math.min(Math.max(0, (prevSameSide - here) * 1000), MAX_REALTIME_MS);
}

/**
 * Plays back the server-replayed ply sequence of one game. Each ply's `position` is the id
 * of the board after the move, linked to its entity page: the same position every other
 * game that reached it shares. Clocks are the readings the PGN comments wrote, shown only
 * when every ply has one.
 */
/** `openingsAt(ply)`: the named openings holding the position shown at that ply (0 = start), once read. */
export function GameBoard({ game, openingsAt, initialPly=0, active=true }: {
  active?: boolean;
  initialPly?:number; game: ChessGameResponse; openingsAt?: (ply: number) => OpeningLine[] | undefined;
}) {
  const { plies } = game;
  const startFen = game.start_fen ?? START_FEN;
  const white = game.white ?? 'unknown';
  const black = game.black ?? 'unknown';
  const clocks = useMemo(() => plies.map((p) => clockSeconds(p.clock)), [plies]);
  const hasClocks = plies.length > 0 && clocks.every((seconds) => seconds != null);

  const [ply, setPly] = useState(initialPly);
  const replay=useRef<HTMLDivElement>(null);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState<Speed>(hasClocks ? 'clock' : 'normal');
  const [flip, setFlip] = useState(false);
  const boardRef = useRef<HTMLDivElement | null>(null);
  const listRef = useRef<HTMLOListElement | null>(null);

  const atEnd = ply >= plies.length;
  const current = ply > 0 ? plies[ply - 1] : null;
  const fen = current?.fen ?? startFen;

  const lastMove = useMemo(
    () => (current ? { from: current.uci.slice(0, 2), to: current.uci.slice(2, 4) } : null),
    [current],
  );

  useEffect(() => {
    if (!active) { setPlaying(false); return; }
    if (!playing || atEnd) { if (atEnd) setPlaying(false); return; }
    const delay = speed === 'clock' ? realtimeGapMs(clocks, ply) : FIXED_MS[speed];
    const t = setTimeout(() => setPly((p) => p + 1), delay);
    return () => clearTimeout(t);
  }, [active, playing, ply, atEnd, speed, clocks]);

  // Scroll only the move list; the page's own scroll position is never moved by a ply change.
  useEffect(() => {
    const list = listRef.current;
    const active = list?.querySelector<HTMLElement>('[data-active="true"]');
    if (list && active) keepMoveVisible(list, active);
  }, [ply]);

  const step = useCallback((delta: number) => {
    setPlaying(false);
    setPly((p) => Math.min(plies.length, Math.max(0, p + delta)));
  }, [plies.length]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey || !(e.target instanceof HTMLElement)
          || !replay.current?.contains(e.target) || e.target.closest('input,textarea,select,[contenteditable=true],[role=slider]')
          || (e.key===' ' && e.target.closest('button,a'))) return;
      if (e.key === 'ArrowRight') { e.preventDefault(); step(1); }
      else if (e.key === 'ArrowLeft') { e.preventDefault(); step(-1); }
      else if (e.key === 'Home') { e.preventDefault(); setPlaying(false); setPly(0); }
      else if (e.key === 'End') { e.preventDefault(); setPlaying(false); setPly(plies.length); }
      else if (e.key === ' ') { e.preventDefault(); setPlaying((p) => !p); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [step, plies.length]);

  if (plies.length === 0) {
    return !game.complete ? (
      <Muted className={styles.note}>Replay unavailable: this game did not replay.</Muted>
    ) : (
      <Muted>This recorded game ended before its first move.</Muted>
    );
  }

  // Clocks are per-side: show each player their own most recent reading.
  const clockFor = (isWhite: boolean): number | null => {
    if (!hasClocks) return null;
    for (let i = ply - 1; i >= 0; i--) if (plies[i].white_moved === isWhite) return clocks[i];
    return null;
  };

  const topName = flip ? white : black;
  const botName = flip ? black : white;
  const topClock = clockFor(flip);
  const botClock = clockFor(!flip);

  return (
    <div className={layout.replay} ref={replay} tabIndex={0} role="group" aria-label="Game replay. Use left and right arrows to move.">
      <div className={styles.boardCol}>
        <div className={styles.clockRow}>
          <span className={styles.sideName}>{topName}</span>
          {hasClocks ? <span className={styles.clock}>{mmss(topClock)}</span> : null}
        </div>

        <div className={layout.replayBoard}>
          <Board
            fen={fen}
            legal={[]}
            sel={null}
            drag={null}
            marks={new Set()}
            userArrows={[]}
            showPick={false}
            whiteEval=""
            evalFrac={0.5}
            evalDetail=""
            boardRef={boardRef}
            flip={flip}
            lastMove={lastMove}
            readOnly
            displayOnly
            onPointerDown={() => {}}
            onPointerUp={() => {}}
            onDragMove={() => {}}
          />
        </div>

        <div className={styles.clockRow}>
          <span className={styles.sideName}>{botName}</span>
          {hasClocks ? <span className={styles.clock}>{mmss(botClock)}</span> : null}
        </div>

        <div className={styles.transport}>
          <Button variant="ghost" onClick={() => { setPlaying(false); setPly(0); }} aria-label="Start" disabled={ply === 0}>⏮</Button>
          <Button variant="ghost" onClick={() => step(-1)} aria-label="Previous move" disabled={ply === 0}>◀</Button>
          <Button onClick={() => (atEnd ? (setPly(0), setPlaying(true)) : setPlaying((p) => !p))} aria-label={playing ? 'Pause' : 'Play'}>
            {playing ? '❚❚' : atEnd ? '↻' : '▶'}
          </Button>
          <Button variant="ghost" onClick={() => step(1)} aria-label="Next move" disabled={atEnd}>▶</Button>
          <Button variant="ghost" onClick={() => { setPlaying(false); setPly(plies.length); }} aria-label="End" disabled={atEnd}>⏭</Button>
          <Button variant="ghost" onClick={() => setFlip((f) => !f)} aria-label="Flip board">⇅</Button>
        </div>

        {openingsAt && (
          <section className={layout.plyOpenings} aria-label="Openings at this move">
            <OpeningList openings={openingsAt(ply) ?? []}
              emptyText={ply === 0 ? 'The starting position.' : 'Out of book: no named opening contains this position.'} />
          </section>
        )}

        <Range
          className={styles.scrub}
          min={0}
          max={plies.length}
          value={ply}
          onChange={(e) => { setPlaying(false); setPly(Number(e.target.value)); }}
          aria-label="Scrub through the game"
        />

        <div className={styles.speedRow}>
          <SegmentedControl
            label="Playback speed"
            options={hasClocks ? SPEED_LABELS : SPEED_LABELS.slice(1)}
            value={LABEL_OF[speed]}
            onValueChange={(v) => setSpeed(SPEED_OF[v])}
          />
          <Muted className={styles.speedNote}>
            {speed === 'clock'
              ? 'playback approximates elapsed time from available clocks'
              : 'fixed interval between moves'}
          </Muted>
        </div>
      </div>

      <div className={styles.movesCol}>
        <div className={styles.movesHead}>
          <span>{ply === 0 ? 'Starting position' : `${current!.white_moved ? 'White' : 'Black'} played ${current!.san}`}</span>
          <Link to={`/chess/games/${game.id}?ply=${ply}`}>Link to ply {ply}</Link>
          {current?.position && /^[0-9a-f]{32}$/i.test(current.position) ? (
            <Link className={styles.playerLink} to={`/explore/entity/${current.position}`}>
              open this position ›
            </Link>
          ) : null}
        </div>
        <ol className={styles.moveList} ref={listRef}>
          {plies.map((p, i) => (
            <li key={p.ply}>
              {p.white_moved ? <span className={styles.moveNo}>{Math.floor(i / 2) + 1}.</span> : null}
              <UnstyledButton
                type="button"
                data-active={ply === i + 1}
                className={styles.moveBtn}
                onClick={() => { setPlaying(false); setPly(i + 1); }}
              >
                {p.san}
                {hasClocks ? <span className={styles.moveClock}>{mmss(clocks[i])}</span> : null}
              </UnstyledButton>
            </li>
          ))}
        </ol>
        {!game.complete ? (
          <Muted className={styles.note}>Replay stopped: this game did not replay past the last move shown.</Muted>
        ) : null}
      </div>
    </div>
  );
}
