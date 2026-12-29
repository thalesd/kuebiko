import { observeServerTime } from './clock';

export type RobotState = 'Offline' | 'Idle' | 'Navigating' | 'Stopped';
export type Cause = 'unknown' | 'battery_depleted' | 'configuration' | 'obstacle';
export type MissionStatus = 'Active' | 'Succeeded' | 'Aborted' | 'BatteryDepleted' | 'Canceled';

export interface Robot {
  id: string;
  state: RobotState;
  batteryPercent: number | null;
  missionId: string | null;
  lastSeenAt: string | null;
  openIncident: { id: string; cause: Cause; stoppedAt: string } | null;
}

export interface Incident {
  id: string;
  robotId: string;
  missionId: string | null;
  cause: Cause;
  stoppedAt: string;
  openedAt: string;
  resolvedAt: string | null;
  downtimeSeconds: number | null;
}

export interface IncidentPage {
  items: Incident[];
  page: number;
  pageSize: number;
  total: number;
}

export interface Evidence {
  cause: Cause;
  description: string;
  value: string;
  at: string;
  messageId: string;
}

export interface TelemetryPoint {
  at: string;
  odometer: number;
  linearSpeed: number;
  batteryPercent: number;
  nearObstacleRatio: number;
}

export interface IncidentDetail extends Omit<Incident, 'missionId'> {
  candidates: Cause[];
  ruleVersion: number;
  mission: {
    id: string;
    status: MissionStatus;
    reason: string | null;
    startedAt: string | null;
    endedAt: string | null;
  } | null;
  evidence: Evidence[];
  telemetry: TelemetryPoint[];
}

export class NotFoundError extends Error {}

const TIMEOUT_MS = 15_000;

export async function get<T>(url: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(url, {
    signal: AbortSignal.any([signal, AbortSignal.timeout(TIMEOUT_MS)]),
    cache: 'no-store',
  });
  if (response.status === 404) throw new NotFoundError(`${url} was not found`);
  if (!response.ok) throw new Error(`The server answered with status ${response.status}`);
  observeServerTime(response.headers.get('Date'));
  return (await response.json()) as T;
}
