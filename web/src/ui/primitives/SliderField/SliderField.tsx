import { forwardRef, useId } from 'react';
import { sliderValue } from './sliderValue';
import { cn } from '../../lib/cn';
import styles from './SliderField.module.css';

export interface SliderFieldProps {
  min: number;
  max: number;
  step?: number;
  value: string;
  onChange: (value: string) => void;
  className?: string;
  disabled?: boolean;
  /** Accessible name for both paired inputs; the surrounding Field label is visual only. */
  label?: string;
}

export const SliderField = forwardRef<HTMLDivElement, SliderFieldProps>(function SliderField(
  { min, max, step = 1, value, onChange, className, disabled, label },
  ref,
) {
  const { valid, increment, numberStep, problem } = sliderValue(value, min, max, step);
  const errorId = useId();

  return (
    <div ref={ref} className={cn(styles.root, className)}>
      <input
        type="range"
        className={styles.range}
        min={min}
        max={max}
        step={increment}
        value={valid ? value : min}
        disabled={disabled || !valid}
        aria-hidden={!valid}
        onChange={event => onChange(event.currentTarget.value)}
        aria-label={label}
      />
      <input
        type="number"
        className={styles.number}
        min={min}
        max={max}
        step={numberStep}
        value={value}
        required
        aria-invalid={!valid}
        aria-describedby={problem ? errorId : undefined}
        disabled={disabled}
        onChange={event => onChange(event.currentTarget.value)}
        aria-label={label ? `${label} value` : undefined}
      />
      {problem && <span role="alert" id={errorId} className={styles.problem}>{problem}</span>}
    </div>
  );
});
