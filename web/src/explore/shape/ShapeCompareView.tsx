import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { Badge, Button, ErrorText, Field, Input, LoadingText, Muted, Panel, Stack } from '@ui';
import { plainMessage } from '../../api/client';
import { useAppStore } from '../../store';
import { WorldLink } from '../../world/WorldLink';
import { exploreShape, type ExploreShapeComparisonResponse } from '../api';
import { TrajectoryPlot } from './TrajectoryPlot';
import styles from './ShapeCompareView.module.css';

const isHandle = (s: string) => /^[a-f0-9]{32}$/i.test(s);

/** Realized 4-D trajectory comparison using native Fréchet, DTW, and Hausdorff distances. */
export function ShapeCompareView() {
  const [params] = useSearchParams();
  const nav = useNavigate();
  const { tenant, quoteId } = useAppStore();
  const x = params.get('x')?.trim() ?? '';
  const y = params.get('y')?.trim() ?? '';
  const [draftX, setDraftX] = useState(x);
  const [draftY, setDraftY] = useState(y);
  const [data, setData] = useState<ExploreShapeComparisonResponse | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    setDraftX(x);
    setDraftY(y);
  }, [x, y]);

  useEffect(() => {
    setData(null);
    setLoading(false);
    setErr(null);
    if (!x || !y) return;
    const ac = new AbortController();
    setLoading(true);
    setErr(null);
    exploreShape(x, y, { tenant, quoteId, signal: ac.signal })
      .then(res => {
        if (ac.signal.aborted) return;
        for (const [reference, side] of [[x, res.x], [y, res.y]] as const) {
          if (isHandle(reference) && reference.toLowerCase() !== side.entity_id_hex.toLowerCase())
            throw new Error('The comparison returned a different entity ID.');
        }
        if (isHandle(x)) setDraftX(old => old === x ? res.x.label : old);
        if (isHandle(y)) setDraftY(old => old === y ? res.y.label : old);
        setData(res);
      })
      .catch((e) => { if (!ac.signal.aborted) setErr(plainMessage(e)); })
      .finally(() => { if (!ac.signal.aborted) setLoading(false); });
    return () => ac.abort();
  }, [x, y, tenant, quoteId]);

  function submit(swap = false) {
    const left = isHandle(x) && draftX === data?.x.label ? x : draftX;
    const right = isHandle(y) && draftY === data?.y.label ? y : draftY;
    const [first, second] = swap ? [right, left] : [left, right];
    if (!draftX.trim() || !draftY.trim()) return;
    nav(`/explore/shape?x=${encodeURIComponent(first.trim())}&y=${encodeURIComponent(second.trim())}`);
  }

  return (
    <div className={styles.page}>
      <Stack gap={3}>
        <header>
          <h2>Compare shapes</h2>
          <Muted>Each path follows the ordered parts of an entity through four dimensions. The distances measure form. Meanings and relationships come from witnessed claims.</Muted>
        </header>

        <form className={styles.picker} onSubmit={(e) => { e.preventDefault(); submit(); }}>
          <Field label="First subject" htmlFor="shape-x">
            <Input id="shape-x" value={draftX} onChange={(e) => setDraftX(e.target.value)} placeholder="Word or entity ID" />
          </Field>
          <Muted>vs</Muted>
          <Field label="Second subject" htmlFor="shape-y">
            <Input id="shape-y" value={draftY} onChange={(e) => setDraftY(e.target.value)} placeholder="Word or entity ID" />
          </Field>
          <div className={styles.metrics}>
            <Button type="submit" disabled={!draftX.trim() || !draftY.trim()}>Compare shape</Button>
            <Button type="button" variant="ghost" onClick={() => submit(true)} disabled={!draftX.trim() || !draftY.trim()}>Swap subjects</Button>
          </div>
        </form>

        {err && <ErrorText role="alert">{err}</ErrorText>}
        {loading && !data && <LoadingText>Reading realized 4-D trajectories…</LoadingText>}

        {data && <Panel title={`${data.x.label} vs ${data.y.label}`}>
          <Stack gap={3}>
            <div className={styles.grid}>
              <div><Badge>Fréchet {data.frechet_distance != null ? data.frechet_distance.toFixed(5) : '—'}</Badge>
                <Muted>Smallest possible worst gap while following both paths in order.</Muted></div>
              <div><Badge>DTW {data.dtw_distance != null ? data.dtw_distance.toFixed(5) : '—'}</Badge>
                <Muted>Least total gap along an ordered alignment. Longer paths can add more distance.</Muted></div>
              <div><Badge>Hausdorff {data.hausdorff_distance != null ? data.hausdorff_distance.toFixed(5) : '—'}</Badge>
                <Muted>Largest gap from a vertex to its nearest point in the other set, ignoring order.</Muted></div>
            </div>
            {data.frechet_distance == null && <Muted>Distances require two resolved native trajectories. A computed preview can show the positions alone.</Muted>}
            <TrajectoryPlot key={JSON.stringify([data.x.entity_id_hex, data.y.entity_id_hex])} data={data} />
            {data.x.exists && data.y.exists && <WorldLink to={`/explore/matchup/${data.x.entity_id_hex}/${data.y.entity_id_hex}`}>Compare meanings and claims</WorldLink>}
          </Stack>
        </Panel>}

        {data && (
          <div className={styles.grid}>
            {[data.x, data.y].map((side, index) => (
              <Panel key={index + side.entity_id_hex} title={side.label}>
                <Stack gap={2}>
                  <Muted>
                    <code>{side.entity_id_hex}</code> · {side.exists ? 'Recorded' : 'Computed only'} · reported tier {side.tier ?? 'unknown'} · {side.points.length} realized vertices ·{' '}
                    <WorldLink to={`/explore/entity/${side.entity_id_hex}`}>Open entity</WorldLink>
                  </Muted>
                  {side.location && <div>Entity coordinates [{[side.location.x,side.location.y,side.location.z,side.location.m].map(v => v.toFixed(6)).join(', ')}]
                    {side.location.hilbert != null && <Muted>Hilbert index key <code>{side.location.hilbert}</code></Muted>}</div>}
                  <details><summary>All coordinates ({side.points.length})</summary>
                  <ol className={styles.list}>
                    {side.points.map((pt) => (
                      <li key={pt.ordinal} value={pt.ordinal}>
                        {pt.child_label} {' '}
                        [{pt.x.toFixed(4)}, {pt.y.toFixed(4)}, {pt.z.toFixed(4)}, {pt.m.toFixed(4)}]
                      </li>
                    ))}
                  </ol></details>
                </Stack>
              </Panel>
            ))}
          </div>
        )}
      </Stack>
    </div>
  );
}
