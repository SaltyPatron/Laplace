import { Checkbox, Field, Input, SliderField } from '@ui';
import { QUERY_COUNT_MAX, SHAPE_DIALS, type QueryDials } from './types';
import styles from './DialPanel.module.css';

interface Props {
  shape?: string;
  shapes?: string[];
  idPrefix?: string;
  dials: QueryDials;
  onChange: (next: QueryDials) => void;
}

interface DialSpec {
  label: string;
  help: string;
  min?: number;
  max?: number;
  step?: number;
}

/** What each dial does, in the substrate's terms — the tooltip is the manual. */
const SPEC: Record<keyof QueryDials, DialSpec> = {
  depth: { label: 'depth', help: 'Total hops allowed across the path, including both sides of a connection.' },
  breadth: { label: 'breadth', help: 'Beam width. For reason, this counts connected paths per source reading.' },
  limit: { label: 'limit', help: 'Maximum rows returned after ranking.' },
  steps: { label: 'steps', help: 'How many entities the trajectory descent emits.', min: 1, max: 256 },
  spread: { label: 'spread', help: 'How far down the ranked continuations a step may fall. 0 takes the strongest every time.', min: 0, max: 1, step: 0.05 },
  max_stride: { label: 'stride', help: 'Longest n-gram the descent will match before backing off.', min: 1, max: 8 },
  seed: { label: 'seed', help: 'Pin the generator. Same seed and same dials reproduce the run exactly.' },
  directed: { label: 'directed', help: 'Follow edges only in the direction they were witnessed.' },
  use_geometry: { label: 'geometry heuristic', help: 'Admissible A* using S³ distance. Off is plain Dijkstra.' },
};

/** Renders only the dials the chosen shape consumes (`SHAPE_DIALS`). */
export function DialPanel({ shape, shapes, idPrefix = 'dial', dials, onChange }: Props) {
  const keys = [...new Set((shapes ?? (shape ? [shape] : [])).flatMap(value => SHAPE_DIALS[value] ?? []))];
  if (keys.length === 0) {
    return <p className={styles.none}>This shape takes no dials — it reads what is witnessed and stops.</p>;
  }

  const set = <K extends keyof QueryDials>(key: K, value: QueryDials[K]) =>
    onChange({ ...dials, [key]: value });

  return (
    <div className={styles.panel}>
      {keys.map((key) => {
        const spec = SPEC[key];
        const id = `${idPrefix}-${key}`;

        if (key === 'directed' || key === 'use_geometry') {
          return (
            <Field key={key} label={spec.label} help={spec.help} htmlFor={id} layout="row">
              <Checkbox
                id={id}
                checked={dials[key] as boolean}
                onChange={(e) => set(key, e.target.checked as QueryDials[typeof key])}
              />
            </Field>
          );
        }

        if (key === 'depth' || key === 'breadth' || key === 'limit') {
          return (
            <Field key={key} label={spec.label} help={spec.help} htmlFor={id} layout="row">
              <Input id={id} type="number" min={0} max={QUERY_COUNT_MAX} step={1}
                value={Number.isNaN(dials[key]) ? '' : String(dials[key])}
                onChange={(e) => set(key, e.target.valueAsNumber)} />
            </Field>
          );
        }

        if (key === 'seed') {
          return (
            <Field key={key} label={spec.label} help={spec.help} htmlFor={id} layout="row">
              <Input
                id={id}
                type="number"
                placeholder="unpinned"
                value={dials.seed}
                onChange={(e) => set('seed', e.target.value)}
              />
            </Field>
          );
        }

        const value = Number.isFinite(dials[key]) ? String(dials[key]) : '';
        return (
          <Field
            key={key}
            label={spec.label}
            help={spec.help}
            htmlFor={id}
            layout="row"
            valueDisplay={value}
          >
            <SliderField
              label={spec.label}
              min={spec.min ?? 1}
              max={spec.max ?? 100}
              step={spec.step ?? 1}
              value={value}
              onChange={v => set(key, v === '' ? Number.NaN : Number(v))}
            />
          </Field>
        );
      })}
    </div>
  );
}
