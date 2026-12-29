import { act, fireEvent, screen, within } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { Evidence, IncidentDetail } from './api';
import { detail, fakeApi, fakeLive, incident, open, secondsAfter, stoppedAt } from './testing';

const evidence = (cause: Evidence['cause'], value: string): Evidence => ({
  cause,
  description: `Evidence of ${cause}`,
  value,
  at: secondsAfter(39),
  source: { topic: `topic-${cause}`, headerId: 7, timestamp: stoppedAt },
});
const aborted: IncidentDetail = {
  ...detail,
  cause: 'obstacle',
  candidates: ['obstacle'],
  evidence: [evidence('obstacle', '0.93')],
  mission: { ...detail.mission!, status: 'Aborted', reason: 'No valid path', endedAt: secondsAfter(40) },
  telemetry: [
    { at: secondsAfter(-1), odometer: 4, linearSpeed: 0.21, batteryPercent: 76.5, nearObstacleRatio: 0.2 },
    { at: secondsAfter(0), odometer: 4, linearSpeed: 0, batteryPercent: 76.4, nearObstacleRatio: 0.9 },
    { at: secondsAfter(1), odometer: 4, linearSpeed: 0, batteryPercent: 76.3, nearObstacleRatio: 0.9 },
  ],
};

const show = (answer: IncidentDetail) => {
  fakeApi(() => answer);
  return open('/incidents/a1', fakeLive().live);
};

test('shows the probable cause, its evidence and the timeline in order', async () => {
  show({ ...aborted, resolvedAt: secondsAfter(120), downtimeSeconds: 120 });
  await screen.findByRole('heading', { name: 'Incident of tb3-01' });
  const summary = screen.getByRole('region', { name: 'Summary' });
  within(summary).getByText('Probable cause');
  within(summary).getByText('Obstacle near the robot');
  within(summary).getByText('2 min 00 s');
  within(screen.getByRole('region', { name: 'Evidence' })).getByText('0.93');

  const steps = within(screen.getByRole('region', { name: 'Timeline' })).getAllByRole('listitem');
  expect(steps.map((step) => step.querySelector('strong')!.textContent)).toEqual([
    'Robot stopped',
    'Incident opened',
    'Mission aborted',
    'Incident resolved',
  ]);
  expect(document.body.textContent).not.toMatch(/(?<!Probable )\bCause\b/);
});

test('lists every candidate when the evidence points to several', async () => {
  show({
    ...aborted,
    cause: 'unknown',
    candidates: ['configuration', 'obstacle'],
    evidence: [evidence('configuration', '0.22 -> 1.5'), evidence('obstacle', '0.93')],
  });
  await screen.findByText('Unknown');
  screen.getByText(/There is evidence for 2 candidates: configuration change and obstacle near the robot/);
  const list = within(screen.getByRole('region', { name: 'Evidence' }));
  expect(list.getAllByRole('heading', { level: 3 }).map((heading) => heading.textContent)).toEqual([
    'CandidateConfiguration change',
    'CandidateObstacle near the robot',
  ]);
  list.getByText('0.22 -> 1.5');
  expect(screen.queryByRole('alert')).toBeNull();
});

test('explains an unknown cause without evidence', async () => {
  show(detail);
  await screen.findByText(/The mission is still active: if it aborts/);
  screen.getByText('No evidence recorded.');
  screen.getByText('No telemetry was recorded around this stop.');
  expect(screen.queryByRole('alert')).toBeNull();
});

test('reads the chart with the keyboard, and as a table', async () => {
  show(aborted);
  const chart = await screen.findByRole('slider');
  expect(chart.getAttribute('aria-valuetext')).toBe('at the stop: speed 0.00 m/s, battery 76.4%');
  fireEvent.keyDown(chart, { key: 'ArrowLeft' });
  expect(chart.getAttribute('aria-valuetext')).toBe('1 s before the stop: speed 0.21 m/s, battery 76.5%');
  expect(document.querySelectorAll('.table-scroll tbody tr')).toHaveLength(3);
});

test('refreshes when its incident changes and while the 60 s after the stop are recorded', async () => {
  vi.useFakeTimers({ now: Date.parse(secondsAfter(20)), shouldAdvanceTime: true });
  const { live, emit } = fakeLive();
  let answer = detail;
  const fetch = fakeApi(() => answer);
  open('/incidents/a1', live);
  await screen.findByText('Unknown');

  answer = aborted;
  emit({ type: 'incidentUpdated', incident: { ...incident, cause: 'obstacle' } });
  await act(() => vi.advanceTimersByTimeAsync(2100));
  screen.getByText('0.93');

  await act(() => vi.advanceTimersByTimeAsync(60_000));
  const requests = fetch.mock.calls.length;
  expect(requests).toBeGreaterThan(12);
  expect(requests).toBeLessThan(20);
  await act(() => vi.advanceTimersByTimeAsync(60_000));
  expect(fetch).toHaveBeenCalledTimes(requests);
});

test('says when the incident or the page does not exist', async () => {
  fakeApi(() => undefined);
  const view = open('/incidents/a1', fakeLive().live);
  await screen.findByText('This incident does not exist');
  view.unmount();
  open('/nowhere', fakeLive().live);
  screen.getByText('This page does not exist');
});

test('says that a stop nobody saw has no exact time, and names the message behind each evidence', async () => {
  show({ ...aborted, stoppedEarlier: true });
  await screen.findByText(/was not receiving data when the robot stopped/);
  screen.getByText('Robot stopped, at this time or before');
  screen.getByText('topic-obstacle');
});
