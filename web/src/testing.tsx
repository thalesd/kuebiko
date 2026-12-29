import { cleanup, render } from '@testing-library/react';
import { act } from 'react';
import { afterEach, vi } from 'vitest';
import { App } from './App';
import type { Incident, IncidentDetail, Robot } from './api';
import { LiveContext, type Live, type LiveEvent, type LiveState } from './live';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
};
window.scrollTo = () => {};

export const stoppedAt = '2027-01-10T14:00:00.000Z';
export const secondsAfter = (seconds: number) => new Date(Date.parse(stoppedAt) + seconds * 1000).toISOString();

export const robot: Robot = {
  id: 'tb3-01',
  state: 'Navigating',
  offlineReason: null,
  batteryPercent: 76.5,
  missionId: '6f1c2f7e-0000-4000-8000-000000000001',
  lastSeenAt: stoppedAt,
  openIncident: null,
};

export const incident: Incident = {
  id: 'a1',
  robotId: 'tb3-01',
  missionId: robot.missionId,
  cause: 'unknown',
  stoppedAt,
  stoppedEarlier: false,
  openedAt: secondsAfter(15),
  resolvedAt: null,
  downtimeSeconds: null,
};

export const detail: IncidentDetail = {
  ...incident,
  candidates: [],
  ruleVersion: 1,
  mission: { id: robot.missionId!, status: 'Active', reason: null, startedAt: secondsAfter(-40), endedAt: null },
  evidence: [],
  telemetry: [],
};

export function fakeLive() {
  let state: LiveState = { status: 'live', connections: 1 };
  const stateListeners = new Set<() => void>();
  const eventListeners = new Set<(event: LiveEvent) => void>();
  const live: Live = {
    getState: () => state,
    onState: (listener) => (stateListeners.add(listener), () => void stateListeners.delete(listener)),
    onEvent: (listener) => (eventListeners.add(listener), () => void eventListeners.delete(listener)),
  };
  return {
    live,
    set: (next: Partial<LiveState>) =>
      act(() => {
        state = { ...state, ...next };
        stateListeners.forEach((listener) => listener());
      }),
    emit: (event: LiveEvent) => act(() => eventListeners.forEach((listener) => listener(event))),
  };
}

/** Answers each path with what the function returns, or with 404. A thrown error is a network failure. */
export function fakeApi(answer: (path: string) => unknown) {
  const fetch = vi.fn(async (path: string) => {
    const body = await answer(path);
    return body === undefined ? new Response(null, { status: 404 }) : Response.json(body);
  });
  vi.stubGlobal('fetch', fetch);
  return fetch;
}

export function open(path: string, live: Live) {
  window.history.replaceState(null, '', path);
  return render(
    <LiveContext value={live}>
      <App />
    </LiveContext>,
  );
}
