import { act, fireEvent, screen, within } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { Incident, Robot } from './api';
import { fakeApi, fakeLive, incident, open, robot, secondsAfter, stoppedAt } from './testing';

const page = (items: Incident[], total = items.length, number = 1) => ({ items, page: number, pageSize: 10, total });
const stopped: Robot = {
  ...robot,
  state: 'Stopped',
  openIncident: { id: incident.id, cause: 'obstacle', stoppedAt, stoppedEarlier: false },
};

function serve(robots: Robot[], incidents: Incident[] = [], total?: number) {
  return fakeApi((path) => (path === '/api/robots' ? robots : page(incidents, total, Number(new URL(path, 'http://x').searchParams.get('page')))));
}

test('shows a stopped robot, for how long and the probable cause', async () => {
  vi.useFakeTimers({ now: Date.parse(secondsAfter(65)), shouldAdvanceTime: true });
  serve([stopped]);
  open('/', fakeLive().live);
  const card = (await screen.findByRole('heading', { name: 'tb3-01' })).closest('li')!;
  within(card).getByText('Stopped');
  within(card).getByText('Probable cause');
  within(card).getByText('Obstacle near the robot');
  within(card).getByText('77%');
  within(card).getByText(/^1 min 0\d s$/);
  await act(() => vi.advanceTimersByTimeAsync(60_000));
  within(card).getByText(/^2 min 0\d s$/);
});

test('tells a robot turned off from one whose connection fell', async () => {
  serve([
    { ...robot, state: 'Offline', offlineReason: 'TurnedOff' },
    { ...robot, id: 'tb3-02', state: 'Offline', offlineReason: 'ConnectionLost' },
    { ...robot, id: 'tb3-03', state: 'Offline', offlineReason: 'Silent' },
  ]);
  open('/', fakeLive().live);
  const badge = async (name: string) =>
    (await screen.findByRole('heading', { name })).closest('li')!.querySelector('.badge')!.textContent;
  expect([await badge('tb3-01'), await badge('tb3-02'), await badge('tb3-03')]).toEqual([
    'Turned off',
    'Connection lost',
    'Not responding',
  ]);
});

test('does not give an exact time to a stop that nobody saw', async () => {
  const unseen = { ...incident, stoppedEarlier: true, resolvedAt: secondsAfter(90), downtimeSeconds: 90 };
  serve([], [unseen]);
  open('/', fakeLive().live);
  const row = (await screen.findByRole('link', { name: 'Unknown' })).closest('tr')!;
  expect(row.textContent).toContain('or before');
  expect(row.textContent).toContain('At least 1 min 30 s');
});

test('follows live events without reloading', async () => {
  const { live, emit } = fakeLive();
  const incidents: Incident[] = [];
  serve([robot], incidents);
  open('/', live);
  await screen.findByText('Navigating');
  await screen.findByText(/^No incidents/);

  incidents.push(incident);
  emit({ type: 'robotUpdated', robot: stopped });
  emit({ type: 'incidentOpened', incident });
  screen.getByText('Stopped');
  screen.getByText('Robot tb3-01 stopped. An incident was opened.');
  await screen.findByRole('link', { name: 'Unknown' }, { timeout: 4000 });

  emit({ type: 'incidentUpdated', incident: { ...incident, resolvedAt: secondsAfter(90), downtimeSeconds: 90 } });
  screen.getByText('Resolved');
  screen.getByText('1 min 30 s');
});

test('a slow answer does not overwrite what arrived live meanwhile', async () => {
  const { live, emit } = fakeLive();
  const answer = Promise.withResolvers<Robot[]>();
  fakeApi((path) => (path === '/api/robots' ? answer.promise : page([])));
  open('/', live);
  emit({ type: 'robotUpdated', robot: stopped });
  answer.resolve([robot, { ...robot, id: 'tb3-02' }]);
  await screen.findByText('tb3-02');
  screen.getByText('Stopped');
});

test('warns while disconnected and fetches everything after reconnecting', async () => {
  const { live, set } = fakeLive();
  const fetch = serve([robot]);
  open('/', live);
  await screen.findByText('Navigating');
  set({ status: 'lost' });
  screen.getByText(/may be out of date/);
  screen.getByText('Navigating');

  fetch.mockClear();
  set({ status: 'live', connections: 2 });
  expect(screen.queryByText(/may be out of date/)).toBeNull();
  expect(fetch.mock.calls.map(([path]) => path).toSorted()).toEqual(['/api/incidents?page=1&pageSize=10', '/api/robots']);
  await act(async () => {});
});

test('says what failed, keeps trying and recovers', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  let down = true;
  fakeApi((path) => {
    if (down) throw new TypeError('Failed to fetch');
    return path === '/api/robots' ? [robot] : page([]);
  });
  open('/', fakeLive().live);
  await screen.findByText(/Could not load the robots/);
  down = false;
  await act(() => vi.advanceTimersByTimeAsync(5100));
  screen.getByText('tb3-01');
  expect(screen.queryByRole('alert')).toBeNull();
});

test('names the page shown while another does not load', async () => {
  fakeApi((path) => {
    if (path.includes('page=2')) throw new TypeError('Failed to fetch');
    return path === '/api/robots' ? [] : page([incident], 25);
  });
  open('/', fakeLive().live);
  await screen.findByText('Page 1 of 3 (25 incidents)');
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByText(/Could not refresh the incidents/);
  screen.getByText('Page 1 of 3 (25 incidents)');
});

test('keeps the page of incidents in the address', async () => {
  const fetch = serve([], [incident], 25);
  open('/', fakeLive().live);
  await screen.findByText('Page 1 of 3 (25 incidents)');
  const next = screen.getByRole('button', { name: 'Next' });
  fireEvent.click(next);
  await screen.findByText('Page 2 of 3 (25 incidents)');
  expect(window.location.search).toBe('?page=2');
  expect(fetch).toHaveBeenLastCalledWith('/api/incidents?page=2&pageSize=10', expect.anything());
  await act(async () => {});
});
