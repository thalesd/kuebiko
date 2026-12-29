import { expect, test, vi } from 'vitest';
import { connectLive, type LiveEvent } from './live';
import { robot } from './testing';

type Callback = (...args: never[]) => void;

function fakeConnection(start: () => Promise<void>) {
  const callbacks: Record<string, Callback> = {};
  const keep = (name: string) => (callback: Callback) => void (callbacks[name] = callback);
  return {
    callbacks,
    start: vi.fn(start),
    on: (name: string, callback: Callback) => keep(name)(callback),
    onclose: keep('close'),
    onreconnecting: keep('reconnecting'),
    onreconnected: keep('reconnected'),
  };
}

test('keeps trying when the first connection fails', async () => {
  vi.useFakeTimers();
  let up = false;
  const connection = fakeConnection(() => (up ? Promise.resolve() : Promise.reject(new Error('refused'))));
  const live = connectLive(connection);
  await vi.advanceTimersByTimeAsync(120_000);
  expect(connection.start.mock.calls.length).toBeGreaterThan(20);
  expect(live.getState()).toEqual({ status: 'lost', connections: 0 });

  up = true;
  await vi.advanceTimersByTimeAsync(5000);
  expect(live.getState()).toEqual({ status: 'live', connections: 1 });
});

test('counts reconnections and connects again after the server closes', async () => {
  vi.useFakeTimers();
  const connection = fakeConnection(() => Promise.resolve());
  const live = connectLive(connection);
  await vi.advanceTimersByTimeAsync(0);
  connection.callbacks.reconnecting!();
  expect(live.getState()).toEqual({ status: 'lost', connections: 1 });
  connection.callbacks.reconnected!();
  expect(live.getState()).toEqual({ status: 'live', connections: 2 });
  connection.callbacks.close!();
  await vi.advanceTimersByTimeAsync(0);
  expect(live.getState()).toEqual({ status: 'live', connections: 3 });
});

test('passes events on until the listener leaves', () => {
  const connection = fakeConnection(() => Promise.resolve());
  const events: LiveEvent[] = [];
  const leave = connectLive(connection).onEvent((event) => events.push(event));
  connection.callbacks.robotUpdated!(robot as never);
  leave();
  connection.callbacks.robotUpdated!(robot as never);
  expect(events).toEqual([{ type: 'robotUpdated', robot }]);
});
