import { useState } from 'react';
import { Muted } from '@ui';
import { WorldLink } from '../../world/WorldLink';
import type { ExploreShapeComparisonResponse, ShapePoint4D } from '../api';
import styles from './ShapeCompareView.module.css';

const axes = ['x','y','z','m'] as const;
type Axis = typeof axes[number];
type Cursor = { side: number; index: number };
const symbol = (p: ShapePoint4D) => p.child_label || p.child_id || String(p.ordinal);
const value = (n: number) => n.toFixed(4);

export function TrajectoryPlot({ data }: { data: ExploreShapeComparisonResponse }) {
  const sides = [data.x, data.y];
  const [cursor, select] = useState<Cursor>({ side: 0, index: 0 });
  const [plane, setPlane] = useState('xy');
  const [zoom, setZoom] = useState(false);
  const focus = sides[cursor.side].points[cursor.index];
  const n = Math.max(...sides.map(s => s.points.length));
  if (!n) return <Muted>No trajectory is available.</Muted>;
  const axisX = plane[0] as Axis;
  const axisY = plane[1] as Axis;
  const isSelected = (side: number, i: number) => side === cursor.side && i === cursor.index;
  const colors = ['var(--color-accent)', 'var(--color-confirm)'];
  const paths = sides.map(s => s.points);
  // An equal unit has the same screen length in both projection axes.
  let lowX = Infinity, lowY = Infinity, highX = -Infinity, highY = -Infinity;
  for (const path of paths) for (const p of path) {
    lowX = Math.min(lowX, p[axisX]); highX = Math.max(highX, p[axisX]);
    lowY = Math.min(lowY, p[axisY]); highY = Math.max(highY, p[axisY]);
  }
  const span = zoom ? Math.max(highX - lowX, highY - lowY) || 2 : 2;
  const midX = zoom ? (lowX + highX) / 2 : 0, midY = zoom ? (lowY + highY) / 2 : 0;
  type Position = Pick<ShapePoint4D, Axis>;
  const px = (p: Position) => 160 + 248 * (p[axisX] - midX) / span;
  const py = (p: Position) => 150 - 248 * (p[axisY] - midY) / span;
  const pos = (index: number) => 44 + index * 340 / Math.max(1, n - 1);
  const pointTitle = (side: number, i: number) =>
    `${sides[side].label} · ${i + 1} · ${symbol(paths[side][i])}`;
  return <div className={styles.plot}>
    {sides.map((side, s) => <div className={styles.sequence} key={s}>
      <strong style={{ color: colors[s] }}>{s ? 'B' : 'A'} · {side.label}
        {side.location && <> · radius {side.location.radius.toFixed(6)}</>}</strong>
      <div className={styles.steps} role="group" aria-label={`${side.label} ordered vertices`}>
        {side.points.map((p, i) => <button type="button" key={p.ordinal}
          aria-label={pointTitle(s, i)} title={pointTitle(s, i)}
          aria-pressed={isSelected(s, i)}
          data-match={!!p.child_id && p.child_id === focus?.child_id}
          onClick={() => select({ side: s, index: i })}>
          <small>{p.ordinal}</small><span>{symbol(p)}</span>
        </button>)}
      </div>
    </div>)}
    {focus && <div className={styles.selection} aria-live="polite">
      <strong>{cursor.side ? 'B' : 'A'} · {focus.ordinal}</strong>
      {focus.child_id ? <WorldLink to={`/explore/entity/${focus.child_id}`}>{symbol(focus)}</WorldLink> : symbol(focus)}
      {axes.map(a => <span key={a}>{a.toUpperCase()} {value(focus[a])}</span>)}
    </div>}
    <div className={styles.charts}>
      <div>
        <strong>Coordinates by position</strong>
        <svg viewBox="0 0 420 314" role="img" aria-label="X, Y, Z and M by vertex position, each from minus one to one">
          {axes.map((axis, a) => {
            const middle = 39 + a * 72;
            const y = (p: ShapePoint4D) => middle - 30 * p[axis];
            return <g key={axis}>
              <text x="7" y={middle + 5}>{axis.toUpperCase()}</text>
              {[-30,0,30].map(d => <line key={d} x1={34} x2={396} y1={middle+d} y2={middle+d}
                stroke="currentColor" opacity={d ? .12 : .35} />)}
              {paths.map((path,s) => <g key={s} stroke={colors[s]} fill={colors[s]}>
                <polyline points={path.map((p,i) => `${pos(i)},${y(p)}`).join(' ')}
                  fill="none" strokeWidth="2" strokeDasharray={s ? '5 3' : undefined} />
                {path.map((p,i) => <circle key={i} cx={pos(i)} cy={y(p)} r={isSelected(s,i) ? 5 : 2.5}
                  onClick={() => select({side:s,index:i})}><title>{pointTitle(s,i)} · {value(p[axis])}</title></circle>)}
              </g>)}
            </g>;
          })}
          <line x1={pos(cursor.index)} x2={pos(cursor.index)} y1={5} y2={287} stroke="currentColor" strokeDasharray="2 3" />
          <text x="40" y="308">1</text>
          {n > 1 && <text x="384" y="308" textAnchor="middle">{n}</text>}
          <text x="210" y="308" textAnchor="middle">Position</text>
        </svg>
        <Muted>Each axis runs from −1 to 1. A is solid and B is dashed. Select a position above to inspect its coordinates.</Muted>
      </div>
      <div>
        <div className={styles.metrics}><label>Projection <select value={plane} onChange={e => setPlane(e.target.value)}>
          {['xy','zm','xz','xm','yz','ym'].map(pair => <option value={pair} key={pair}>{pair.toUpperCase()}</option>)}
        </select></label>
        <label><input type="checkbox" checked={zoom} onChange={e => setZoom(e.target.checked)} /> Zoom to paths</label></div>
        <svg viewBox="0 0 314 314" role="img" aria-label={`Equal-scale ${plane.toUpperCase()} projection`}>
          <rect x={36} y={26} width={248} height={248} stroke="currentColor" fill="none" opacity={.35}/>
          {!zoom && <g>
            <circle cx={160} cy={150} r={124} fill="currentColor" fillOpacity={.04} stroke="currentColor" strokeOpacity={.65}/>
            <path d="M36 150H284M160 26V274" stroke="currentColor" strokeDasharray="3 3" opacity={.38}/>
            <circle cx={160} cy={150} r={2.5} fill="currentColor"/><text x={166} y={166}>0</text>
          </g>}
          <text x={160} y={306} textAnchor="middle">{axisX.toUpperCase()}</text>
          <text x={12} y={152}>{axisY.toUpperCase()}</text>
          <text x={32} y={297}>{value(midX - span/2)}</text>
          <text x={288} y={297} textAnchor="end">{value(midX + span/2)}</text>
          <text x={32} y={15}>{value(midY + span/2)}</text>
          <text x={12} y={274} transform="rotate(-90 12 274)">{value(midY - span/2)}</text>
          {paths.map((path,s) => <g key={s} fill={colors[s]} stroke={colors[s]}>
            <polyline points={path.map(p => `${px(p)},${py(p)}`).join(' ')}
              fill="none" strokeWidth="2" strokeDasharray={s ? '5 3' : undefined} />
            {path.map((p,i) => <circle key={i} cx={px(p)} cy={py(p)} r="3.5"
              onClick={() => select({side:s,index:i})}><title>{pointTitle(s,i)}</title></circle>)}
          </g>)}
          {focus && <circle cx={px(focus)} cy={py(focus)} r={8} stroke="currentColor" strokeWidth={2} fill="none"/>}
          {sides.map(({location:p,label},s) => p && <g key={s} transform={`translate(${px(p)},${py(p)})`}>
            <path d="M0 -6L6 0L0 6L-6 0Z" fill={colors[s]} stroke="currentColor"/>
            <text x={s ? 8 : -8} y={s ? 14 : -8} textAnchor={s ? 'start' : 'end'}>{s ? 'B' : 'A'}</text>
            <title>{label} · radius {p.radius.toFixed(6)}</title>
          </g>)}
        </svg>
        <Muted>{zoom ? 'Equal scale on both axes. Turn off zoom to see the unit ball.' : 'The disk projects B⁴ inside the unit box. Points on S³ can project inside this circle.'} Diamonds mark the two entities. Dots follow their parts.</Muted>
      </div>
    </div>
  </div>;
}
