import { test, expect } from '@playwright/test';
import { sliderValue } from '../src/ui/primitives/SliderField/sliderValue';

test('an offset increment never moves typed counts or either endpoint', () => {
  for (const [max, step, initial] of [[10000, 50, 200], [50000, 100, 500]]) {
    for (const value of [1, initial, max]) {
      const control = sliderValue(String(value), 1, max, step);
      expect(control).toMatchObject({ valid: true, increment: 1, numberStep: 1 });
    }
    for (const raw of ['', ' ', 'NaN', '0', '2.5', String(max + 1)]) {
      expect(sliderValue(raw, 1, max, step).problem).toBeTruthy();
    }
  }
});

test('continuous dials keep off-grid values and an aligned fractional keyboard step', () => {
  expect(sliderValue('0.7', 0, 1, 0.05)).toMatchObject({ valid: true, increment: 0.05 });
  expect(sliderValue('0.73', 0, 1, 0.05)).toMatchObject({ valid: true, increment: 'any' });
  expect(sliderValue('0.3', 0.1, 10, 0.1)).toMatchObject({ valid: true, increment: 0.1 });
  expect(sliderValue('', 0, 1, 0.05).valid).toBe(false);
});
