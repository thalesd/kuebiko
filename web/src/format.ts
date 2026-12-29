import type { Cause, MissionStatus, OfflineReason } from './api';

export const offlineNames: Record<OfflineReason, string> = {
  TurnedOff: 'Turned off',
  ConnectionLost: 'Connection lost',
  Silent: 'Not responding',
};

const dateTime = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'medium' });
const timeOnly = new Intl.DateTimeFormat('en-GB', { timeStyle: 'medium' });

export const formatDateTime = (time: string) => dateTime.format(new Date(time));
export const formatTime = (time: string) => timeOnly.format(new Date(time));

const pad = (value: number) => String(value).padStart(2, '0');

export function formatDuration(seconds: number) {
  const total = Math.max(0, Math.floor(seconds));
  const [days, hours, minutes] = [Math.floor(total / 86400), Math.floor(total / 3600) % 24, Math.floor(total / 60) % 60];
  if (days) return `${days} d ${pad(hours)} h`;
  if (hours) return `${hours} h ${pad(minutes)} min`;
  if (minutes) return `${minutes} min ${pad(total % 60)} s`;
  return `${total} s`;
}

export function formatFromStop(seconds: number) {
  const rounded = Math.round(seconds);
  if (rounded === 0) return 'at the stop';
  return `${formatDuration(Math.abs(rounded))} ${rounded < 0 ? 'before' : 'after'} the stop`;
}

export const causeNames: Record<Cause, string> = {
  unknown: 'Unknown',
  battery_depleted: 'Battery depleted',
  configuration: 'Configuration change',
  obstacle: 'Obstacle near the robot',
};

export const missionEndings: Record<MissionStatus, string> = {
  Active: 'Mission active',
  Succeeded: 'Mission succeeded',
  Aborted: 'Mission aborted',
  BatteryDepleted: 'Mission ended: battery depleted',
  Canceled: 'Mission canceled',
};
