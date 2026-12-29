import { afterEach, expect, test, vi } from 'vitest';
import { observeServerTime, secondsSince } from './clock';
import { formatDuration, formatFromStop } from './format';

afterEach(() => observeServerTime(new Date().toUTCString()));

test.each([
  [-5, '0 s'],
  [59.9, '59 s'],
  [65, '1 min 05 s'],
  [3600, '1 h 00 min'],
  [90_000, '1 d 01 h'],
])('formats %d seconds as %s', (seconds, text) => expect(formatDuration(seconds)).toBe(text));

test('says on which side of the stop a moment is', () => {
  expect(formatFromStop(-12.4)).toBe('12 s before the stop');
  expect(formatFromStop(0.2)).toBe('at the stop');
  expect(formatFromStop(75)).toBe('1 min 15 s after the stop');
});

test('measures the time stopped by the clock of the server', () => {
  vi.useFakeTimers({ now: Date.parse('2027-01-10T12:00:00Z') });
  observeServerTime('Sun, 10 Jan 2027 14:01:00 GMT');
  expect(secondsSince('2027-01-10T14:00:00Z')).toBe(60);
});

test('is never negative', () => {
  expect(secondsSince(new Date(Date.now() + 60_000).toISOString())).toBe(0);
});
