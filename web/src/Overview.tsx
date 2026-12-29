import { useEffect } from 'react';
import type { Incident, IncidentPage, Robot } from './api';
import { causeNames, offlineNames } from './format';
import type { LiveEvent } from './live';
import { Link, navigate, useLocation } from './router';
import { Badge, RequestFailure, Time, TimeSince, TimeStopped } from './ui';
import { useLiveQuery } from './useLiveQuery';

const PAGE_SIZE = 10;

export function Overview() {
  useEffect(() => {
    document.title = 'Overview · Kuebiko';
  }, []);
  return (
    <>
      <h1 tabIndex={-1}>Overview</h1>
      <Robots />
      <Incidents />
    </>
  );
}

const robotQuery = {
  apply(robots: Robot[], event: LiveEvent) {
    if (event.type !== 'robotUpdated') return robots;
    return [...robots.filter(({ id }) => id !== event.robot.id), event.robot];
  },
  refetchOn: (event: LiveEvent) => event.type !== 'robotUpdated',
};

function Robots() {
  const { data, error, retry } = useLiveQuery<Robot[]>('/api/robots', robotQuery);
  return (
    <section aria-labelledby="robots">
      <h2 id="robots">Robots</h2>
      {error && <RequestFailure what="the robots" hasData={!!data} onRetry={retry} />}
      {!data && !error && <p className="panel empty">Loading robots…</p>}
      {data?.length === 0 && (
        <p className="panel empty">No robot has reported yet. Robots appear here with their first message.</p>
      )}
      {!!data?.length && (
        <ul className="robots">
          {data
            .toSorted((a, b) => a.id.localeCompare(b.id))
            .map((robot) => (
              <RobotCard key={robot.id} robot={robot} />
            ))}
        </ul>
      )}
    </section>
  );
}

function RobotCard({ robot }: { robot: Robot }) {
  const { openIncident, batteryPercent } = robot;
  return (
    <li className="panel robot">
      <div className="robot-title">
        <h3>{robot.id}</h3>
        <Badge kind={robot.state} label={robot.offlineReason ? offlineNames[robot.offlineReason] : undefined} />
      </div>
      {openIncident && (
        <div className="stop">
          <div>
            <span className="label">Time stopped</span>
            <strong className="figure">
              {openIncident.stoppedEarlier && 'At least '}
              <TimeSince at={openIncident.stoppedAt} />
            </strong>
          </div>
          <div>
            <span className="label">Probable cause</span>
            <strong>{causeNames[openIncident.cause]}</strong>
          </div>
          <Link href={`/incidents/${openIncident.id}`} aria-label={`View the incident of ${robot.id}`}>
            View incident
          </Link>
        </div>
      )}
      <dl>
        <div>
          <dt>Battery</dt>
          <dd>
            {batteryPercent === null ? (
              'Not reported'
            ) : (
              <>
                <span className="number">{batteryPercent.toFixed(0)}%</span>
                <span className="meter" aria-hidden="true">
                  <span style={{ width: `${Math.min(100, Math.max(0, batteryPercent))}%` }} />
                </span>
              </>
            )}
          </dd>
        </div>
        <div>
          <dt>Mission</dt>
          <dd>{robot.missionId ? <code title={robot.missionId}>{robot.missionId.slice(0, 8)}</code> : 'None'}</dd>
        </div>
        <div>
          <dt>Last seen</dt>
          <dd>{robot.lastSeenAt ? <Time at={robot.lastSeenAt} /> : 'Never'}</dd>
        </div>
      </dl>
    </li>
  );
}

const incidentQuery = {
  apply(page: IncidentPage, event: LiveEvent) {
    if (event.type === 'robotUpdated' || !page.items.some(({ id }) => id === event.incident.id)) return page;
    return { ...page, items: page.items.map((item) => (item.id === event.incident.id ? event.incident : item)) };
  },
  refetchOn: (event: LiveEvent) => event.type === 'incidentOpened',
};

function Incidents() {
  const requested = Number(useLocation().searchParams.get('page'));
  const page = Number.isInteger(requested) && requested > 0 ? requested : 1;
  const { data, error, outdated, retry } = useLiveQuery<IncidentPage>(
    `/api/incidents?page=${page}&pageSize=${PAGE_SIZE}`,
    incidentQuery,
  );
  return (
    <section aria-labelledby="incidents" aria-busy={outdated}>
      <h2 id="incidents">Recent incidents</h2>
      {error && <RequestFailure what="the incidents" hasData={!!data} onRetry={retry} />}
      {!data && !error && <p className="panel empty">Loading incidents…</p>}
      {data?.total === 0 && <p className="panel empty">No incidents. One opens when a robot stops during a mission.</p>}
      {!!data?.total && (
        <div className={outdated ? 'panel outdated' : 'panel'}>
          {data.items.length ? <IncidentTable items={data.items} /> : <p className="empty">There is nothing on this page.</p>}
          <Paging page={page} shown={data.page} pages={Math.ceil(data.total / data.pageSize)} total={data.total} />
        </div>
      )}
    </section>
  );
}

/** The roles are explicit because the style for phones, which is not that of a table, would remove them. */
function IncidentTable({ items }: { items: Incident[] }) {
  return (
    <table className="incidents" role="table">
      <thead role="rowgroup">
        <tr role="row">
          <th role="columnheader">Robot</th>
          <th role="columnheader">Probable cause</th>
          <th role="columnheader">Stopped at</th>
          <th role="columnheader">Time stopped</th>
          <th role="columnheader">Status</th>
        </tr>
      </thead>
      <tbody role="rowgroup">
        {items.map((incident) => (
          <tr role="row" key={incident.id}>
            <td role="cell">{incident.robotId}</td>
            <td role="cell">
              <Link href={`/incidents/${incident.id}`}>{causeNames[incident.cause]}</Link>
            </td>
            <td role="cell">
              <Time at={incident.stoppedAt} />
              {incident.stoppedEarlier && ' or before'}
            </td>
            <td role="cell">
              <TimeStopped incident={incident} />
            </td>
            <td role="cell">
              <Badge kind={incident.resolvedAt ? 'Resolved' : 'Open'} />
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function Paging({ page, shown, pages, total }: { page: number; shown: number; pages: number; total: number }) {
  // aria-disabled instead of disabled: a button that disables itself when clicked would lose the focus.
  const step = (label: string, target: number, possible: boolean) => (
    <button aria-disabled={!possible} onClick={() => possible && navigate(target === 1 ? '/' : `/?page=${target}`)}>
      {label}
    </button>
  );
  return (
    <nav className="paging" aria-label="Pages of incidents">
      {step('Previous', Math.min(page - 1, pages), page > 1)}
      <span aria-live="polite">
        Page {shown} of {pages} ({total} {total === 1 ? 'incident' : 'incidents'})
      </span>
      {step('Next', page + 1, page < pages)}
    </nav>
  );
}
