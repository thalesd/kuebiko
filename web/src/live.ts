import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr';
import { createContext, useContext, useSyncExternalStore } from 'react';
import type { Incident, Robot } from './api';

export type LiveEvent =
  | { type: 'robotUpdated'; robot: Robot }
  | { type: 'incidentOpened' | 'incidentUpdated'; incident: Incident };

export interface LiveState {
  status: 'connecting' | 'live' | 'lost';
  /** Goes up at every connection. Events sent before it were missed, so everything must be fetched again. */
  connections: number;
}

export interface Live {
  getState(): LiveState;
  onState(listener: () => void): () => void;
  onEvent(listener: (event: LiveEvent) => void): () => void;
}

const MAX_RETRY_MS = 5000;
const retryDelay = (attempt: number) => Math.min(500 * 2 ** attempt, MAX_RETRY_MS);

const buildConnection = () =>
  new HubConnectionBuilder()
    .withUrl('/hubs/operations')
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount }) => retryDelay(previousRetryCount),
    })
    .configureLogging(LogLevel.None)
    .build();

type Connection = Pick<HubConnection, 'start' | 'on' | 'onclose' | 'onreconnecting' | 'onreconnected'>;

export function connectLive(connection: Connection = buildConnection()): Live {
  const stateListeners = new Set<() => void>();
  const eventListeners = new Set<(event: LiveEvent) => void>();
  let state: LiveState = { status: 'connecting', connections: 0 };

  const setState = (next: LiveState) => {
    state = next;
    stateListeners.forEach((listener) => listener());
  };
  const connected = () => setState({ status: 'live', connections: state.connections + 1 });
  const lost = () => setState({ ...state, status: 'lost' });
  const emit = (event: LiveEvent) => eventListeners.forEach((listener) => listener(event));

  // Automatic reconnection covers neither a first connection that fails nor a close asked by the server.
  async function start() {
    for (let attempt = 0; ; attempt++) {
      try {
        await connection.start();
        return connected();
      } catch {
        lost();
        await new Promise((resolve) => setTimeout(resolve, retryDelay(attempt)));
      }
    }
  }

  connection.on('robotUpdated', (robot: Robot) => emit({ type: 'robotUpdated', robot }));
  connection.on('incidentOpened', (incident: Incident) => emit({ type: 'incidentOpened', incident }));
  connection.on('incidentUpdated', (incident: Incident) => emit({ type: 'incidentUpdated', incident }));
  connection.onreconnecting(lost);
  connection.onreconnected(connected);
  connection.onclose(() => {
    lost();
    void start();
  });
  void start();

  const subscribe = <T>(listeners: Set<T>, listener: T) => {
    listeners.add(listener);
    return () => void listeners.delete(listener);
  };
  return {
    getState: () => state,
    onState: (listener) => subscribe(stateListeners, listener),
    onEvent: (listener) => subscribe(eventListeners, listener),
  };
}

export const LiveContext = createContext<Live | null>(null);

export function useLive() {
  const live = useContext(LiveContext);
  if (!live) throw new Error('LiveContext is missing');
  return live;
}

export function useLiveState() {
  const live = useLive();
  return useSyncExternalStore(live.onState, live.getState);
}
