import type { ReactNode } from 'react';
import type { RobotState } from './api';
import { useSecondsSince } from './clock';
import { formatDateTime, formatDuration, formatTime } from './format';
import { Link } from './router';

// Each state has a shape of its own, so that it can be told without color or reading.
const shapes: Record<string, ReactNode> = {
  Offline: <path d="M3 3l10 10M13 3L3 13" />,
  Idle: <circle cx="8" cy="8" r="5" />,
  Navigating: <path d="M3 8h10M9 4l4 4-4 4" />,
  Stopped: <path d="M5.5 2h5L14 5.5v5L10.5 14h-5L2 10.5v-5z" fill="currentColor" />,
  Open: <path d="M8 2v7M8 13v.5" />,
  Resolved: <path d="M3 8.5L6.5 12 13 4.5" />,
};

export function Badge({ kind, label = kind }: { kind: RobotState | 'Open' | 'Resolved'; label?: string }) {
  return (
    <span className={`badge ${kind.toLowerCase()}`}>
      <svg viewBox="0 0 16 16" aria-hidden="true">
        {shapes[kind]}
      </svg>
      {label}
    </span>
  );
}

export function Time({ at, short }: { at: string; short?: boolean }) {
  return (
    <time dateTime={at} title={at}>
      {short ? formatTime(at) : formatDateTime(at)}
    </time>
  );
}

export function TimeSince({ at }: { at: string }) {
  return <span className="number">{formatDuration(useSecondsSince(at))}</span>;
}

interface Stop {
  stoppedAt: string;
  stoppedEarlier: boolean;
  downtimeSeconds: number | null;
}

export function TimeStopped({ incident }: { incident: Stop }) {
  return (
    <>
      {incident.stoppedEarlier && 'At least '}
      {incident.downtimeSeconds === null ? (
        <TimeSince at={incident.stoppedAt} />
      ) : (
        <span className="number">{formatDuration(incident.downtimeSeconds)}</span>
      )}
    </>
  );
}

/** What to show in place of the data, or above it when a refresh fails. */
export function RequestFailure({ what, hasData, onRetry }: { what: string; hasData: boolean; onRetry: () => void }) {
  return (
    <div className="notice" role="alert">
      <p>
        {hasData
          ? `Could not refresh ${what}. What you see may be out of date.`
          : `Could not load ${what}. Trying again every few seconds.`}
      </p>
      <button onClick={onRetry}>Try now</button>
    </div>
  );
}

export function NotFound({ what }: { what: string }) {
  return (
    <section className="panel empty">
      <h1 tabIndex={-1}>This {what} does not exist</h1>
      <p>The address may be incomplete or mistyped.</p>
      <Link href="/">Go to the overview</Link>
    </section>
  );
}
