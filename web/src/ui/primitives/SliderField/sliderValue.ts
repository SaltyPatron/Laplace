/** An HTML range rounds off-grid values against min, even for a controlled value. */
export function sliderValue(raw: string, min: number, max: number, step: number) {
  const value = Number(raw);
  const integral = [min, max, step].every(Number.isInteger);
  const valid = raw.trim() !== '' && Number.isFinite(value) && value >= min && value <= max &&
    (!integral || Number.isSafeInteger(value));
  const aligned = (endpoint: number) => {
    const ticks = (endpoint - min) / step;
    return Math.abs(ticks - Math.round(ticks)) <= Number.EPSILON * Math.max(1, Math.abs(ticks)) * 4;
  };
  // Large steps are navigation increments. Exact counts and continuous dials
  // can also be entered directly without the browser moving the thumb.
  const increment = aligned(max) && aligned(value) ? step : integral ? 1 : 'any';
  return {
    valid,
    increment,
    numberStep: integral ? 1 : 'any',
    problem: valid ? null : `Enter a ${integral ? 'whole number' : 'number'} from ${min} to ${max}.`,
  };
}
