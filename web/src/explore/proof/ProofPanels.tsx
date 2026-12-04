/** Storage-proof bit-carrier inspector and Tier-0 distribution experiment panels. */
import { useMemo } from 'react';
import { Range, UnstyledButton } from '@ui';

import type { StorageProofPackedVertexRow } from '../types';
import { GlomeCanvas } from '../glome/GlomeCanvas';
import { NO_TRAJECTORY, carrierLane, compactId, distributionNodes, metadataLane, type CarrierLane } from './proofGeometry';
import styles from './StorageProofView.module.css';

function BitLane({
  axis,
  lane,
  segments,
  encoding = 'fixed exponent −2 · 52 mantissa bits',
}: {
  axis: string;
  lane: CarrierLane;
  segments: { label: string; bits: string }[];
  encoding?: string;
}) {
  return (
    <div className={styles.bitLane}>
      <div className={styles.bitLaneHead}>
        <strong>{axis}</strong>
        <code>float64 0x{lane.rawHex}</code>
        <span>{encoding}</span>
      </div>
      <div className={styles.bitSegments}>
        {segments.map((segment) => (
          <div className={styles.bitSegment} key={segment.label}>
            <span>{segment.label}</span>
            <code>{segment.bits}</code>
          </div>
        ))}
      </div>
    </div>
  );
}

export function BitPackingPanel({ row }: { row: StorageProofPackedVertexRow | null }) {
  if (!row) {
    return (
      <div className={styles.emptyPanel}>
        Select a compositional node with packed vertices to inspect its 212-bit carrier.
      </div>
    );
  }

  const x = carrierLane(row.x);
  const y = carrierLane(row.y);
  const z = carrierLane(row.z);
  const m = metadataLane(row.m);

  return (
    <div className={styles.bitPacking}>
      <div className={styles.carrierSummary}>
        <div>
          <span>Decoded child</span>
          <code title={row.child_id_hex}>{compactId(row.child_id_hex)}</code>
        </div>
        <div>
          <span>Logical ordinal</span>
          <strong>{row.logical_ordinal.toLocaleString()}</strong>
        </div>
        <div>
          <span>Run</span>
          <strong>{row.run_length.toLocaleString()}</strong>
        </div>
        <div>
          <span>Said · outcome · position</span>
          <code>{row.said ?? 0} · {row.outcome ?? 0} · {row.position ?? 0}</code>
        </div>
        <div>
          <span>Spare bits</span>
          <code>0x{(row.spare ?? 0).toString(16)}</code>
        </div>
      </div>

      {/* Canonical layout (Laplace-Native geometry.c, laplace.h): the 128-bit ID is 43 + 43 + 42 bits of the X, Y
          and Z mantissas, the 9 + 9 + 10 bits above them are the vertex's spare bits; M is integer metadata. */}
      <BitLane axis="X" lane={x} segments={[
        { label: 'spare [8:0]', bits: x.bits.slice(1, 10) },
        { label: 'id [42:0]', bits: x.bits.slice(10) },
      ]} />
      <BitLane axis="Y" lane={y} segments={[
        { label: 'spare [17:9]', bits: y.bits.slice(1, 10) },
        { label: 'id [85:43]', bits: y.bits.slice(10) },
      ]} />
      <BitLane axis="Z" lane={z} segments={[
        { label: 'spare [27:18]', bits: z.bits.slice(1, 11) },
        { label: 'id [127:86]', bits: z.bits.slice(11) },
      ]} />
      <BitLane axis="M" lane={m} encoding="integer-valued · 53 exact bits" segments={[
        { label: 'position [17:0]', bits: m.bits.slice(0, 18) },
        { label: 'outcome [1:0]', bits: m.bits.slice(18, 20) },
        { label: 'said [2:0]', bits: m.bits.slice(20, 23) },
        { label: 'run [29:0]', bits: m.bits.slice(23) },
      ]} />
    </div>
  );
}

export function DistributionLab({
  atomWindow,
  occupied,
  setOccupied,
}: {
  atomWindow: number;
  occupied: number;
  setOccupied: (value: number) => void;
}) {
  const bounded = Math.min(atomWindow, Math.max(1, occupied));
  const canonical = useMemo(
    () => distributionNodes(bounded, atomWindow, false),
    [bounded, atomWindow],
  );
  const interleaved = useMemo(
    () => distributionNodes(bounded, atomWindow, true),
    [bounded, atomWindow],
  );

  const canonicalFraction = bounded / atomWindow;
  const openT = interleaved.map((node) => (node.x * node.x + node.y * node.y));
  const openSpan = openT.length
    ? Math.max(...openT) - Math.min(...openT)
    : 0;

  return (
    <section className={styles.section}>
      <div className={styles.sectionHead}>
        <div>
          <h3>Tier-0 distribution experiment</h3>
          <p>
            Compare the retired bounded/latitude mapping with the canonical open/radical-inverse
            mapping. Both preserve DUCET identity order; only the canonical mapping spreads every
            early prefix across the whole shell.
          </p>
        </div>
        <div className={styles.rankControl}>
          <label htmlFor="occupied-ranks">Occupied DUCET prefix</label>
          <Range
            id="occupied-ranks"
            min={1000}
            max={atomWindow}
            step={1000}
            value={bounded}
            onChange={(event) => setOccupied(Number(event.target.value))}
          />
          <output>{bounded.toLocaleString()} / {atomWindow.toLocaleString()}</output>
        </div>
      </div>

      <div className={styles.quickRanks}>
        {[150_000, 250_000, 300_000, atomWindow].map((value) => (
          <UnstyledButton
            type="button"
            key={value}
            className={bounded === value ? styles.smallButtonActive : styles.smallButton}
            onClick={() => setOccupied(value)}
          >
            {value === atomWindow ? 'full window' : value.toLocaleString()}
          </UnstyledButton>
        ))}
      </div>

      <div className={styles.metrics}>
        <div><span>Legacy latitude occupied</span><strong>{(canonicalFraction * 100).toFixed(2)}%</strong></div>
        <div><span>Canonical sampled radial span</span><strong>{(openSpan * 100).toFixed(2)}%</strong></div>
        <div><span>Rendered sample</span><strong>{canonical.length.toLocaleString()} points</strong></div>
      </div>

      <div className={styles.glomePair}>
        <article className={styles.visualCard}>
          <header>
            <strong>Legacy · rank/N latitude</strong>
            <span>Retired band-filling law</span>
          </header>
          <div className={styles.canvasTall}>
            <GlomeCanvas
              nodes={canonical}
              trajectoryPoints={NO_TRAJECTORY}
              projection="placement"
              fill
              note="Retired bounded placement: early DUCET ranks occupy a narrow Hopf-latitude band."
            />
          </div>
        </article>
        <article className={styles.visualCard}>
          <header>
            <strong>Canonical · rank → radical inverse</strong>
            <span>Current Tier-0 law after reseed</span>
          </header>
          <div className={styles.canvasTall}>
            <GlomeCanvas
              nodes={interleaved}
              trajectoryPoints={NO_TRAJECTORY}
              projection="placement"
              fill
              note="Canonical placement: same DUCET ranks, bit-reversed radial parameter, full-shell prefix coverage."
            />
          </div>
        </article>
      </div>

      <p className={styles.caveat}>
        This slider models a contiguous occupied DUCET prefix; it is not a measured census of
        every codepoint humanity actually uses. The reseed intentionally changes Tier-0
        coordinates, Hilbert keys, and all composed centroids so the new substrate starts with
        full-shell coverage rather than inheriting the old latitude band.
      </p>
    </section>
  );
}
