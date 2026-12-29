import { useEffect, useMemo } from 'react';
import { NotFoundError, type Cause, type IncidentDetail } from './api';
import { secondsSince } from './clock';
import { causeNames, formatFromStop, missionEndings } from './format';
import type { LiveEvent } from './live';
import { Link } from './router';
import { StopChart } from './StopChart';
import { Badge, NotFound, RequestFailure, Time, TimeStopped } from './ui';
import { useLiveQuery } from './useLiveQuery';

/** The chart covers 60 s after the stop. The rest gives the last samples time to be stored. */
const RECORDING_SECONDS = 65;
const RECORDING_REFRESH_MS = 3000;

export function IncidentPage({ id }: { id: string }) {
  const options = useMemo(
    () => ({ refetchOn: (event: LiveEvent) => event.type !== 'robotUpdated' && event.incident.id === id }),
    [id],
  );
  const { data, error, refetch, retry } = useLiveQuery<IncidentDetail>(`/api/incidents/${encodeURIComponent(id)}`, options);
  const stoppedAt = data?.stoppedAt;
  const robotId = data?.robotId;

  useEffect(() => {
    document.title = robotId ? `Incident of ${robotId} · Kuebiko` : 'Incident · Kuebiko';
  }, [robotId]);

  useEffect(() => {
    if (!stoppedAt) return;
    const timer = setInterval(() => {
      if (secondsSince(stoppedAt) > RECORDING_SECONDS) clearInterval(timer);
      refetch();
    }, RECORDING_REFRESH_MS);
    if (secondsSince(stoppedAt) > RECORDING_SECONDS) clearInterval(timer);
    return () => clearInterval(timer);
  }, [stoppedAt, refetch]);

  if (!data && error instanceof NotFoundError) return <NotFound what="incident" />;
  return (
    <>
      <Link href="/" className="back">
        ← Overview
      </Link>
      <h1 tabIndex={-1}>Incident{data && ` of ${data.robotId}`}</h1>
      {error && <RequestFailure what="this incident" hasData={!!data} onRetry={retry} />}
      {!data && !error && <p className="panel empty">Loading the incident…</p>}
      {data && <Incident incident={data} />}
    </>
  );
}

function Incident({ incident }: { incident: IncidentDetail }) {
  return (
    <>
      <section className="panel summary" aria-label="Summary">
        <div>
          <span className="label">Probable cause</span>
          <strong className="figure" aria-live="polite">
            {causeNames[incident.cause]}
          </strong>
        </div>
        <div>
          <span className="label">Time stopped</span>
          <strong className="figure">
            <TimeStopped incident={incident} />
          </strong>
        </div>
        <div>
          <span className="label">Status</span>
          <Badge kind={incident.resolvedAt ? 'Resolved' : 'Open'} />
        </div>
        <p>{explain(incident)}</p>
        {incident.stoppedEarlier && (
          <p>Kuebiko was not receiving data when the robot stopped. It stopped at the time shown or before.</p>
        )}
      </section>
      <div className="columns">
        <EvidenceList incident={incident} />
        <Timeline incident={incident} />
      </div>
      <section aria-labelledby="telemetry">
        <h2 id="telemetry">Speed and battery around the stop</h2>
        <div className="panel">
          <StopChart stoppedAt={incident.stoppedAt} telemetry={incident.telemetry} />
        </div>
      </section>
    </>
  );
}

const list = new Intl.ListFormat('en');

function explain({ cause, candidates, mission, resolvedAt }: IncidentDetail) {
  if (cause !== 'unknown') return 'The evidence points to this cause and to no other.';
  if (candidates.length > 1)
    return `There is evidence for ${candidates.length} candidates: ${list.format(
      candidates.map((candidate) => causeNames[candidate].toLowerCase()),
    )}. The evidence does not tell which one stopped the robot, so none is chosen.`;
  if (mission?.status === 'Active' && !resolvedAt)
    return 'There is no evidence for any cause yet. The mission is still active: if it aborts, configuration changes and obstacles are checked too.';
  if (mission?.status !== 'Aborted')
    return 'No evidence of a depleted battery was found. Configuration changes and obstacles are only checked when the mission aborts, and this one did not.';
  return 'No evidence was found for any of the causes that are checked: battery, configuration and obstacles.';
}

function EvidenceList({ incident }: { incident: IncidentDetail }) {
  return (
    <section aria-labelledby="evidence">
      <h2 id="evidence">Evidence</h2>
      <div className="panel">
        {incident.candidates.length === 0 && <p className="empty">No evidence recorded.</p>}
        {incident.candidates.map((candidate) => (
          <Candidate key={candidate} cause={candidate} incident={incident} />
        ))}
      </div>
    </section>
  );
}

function Candidate({ cause, incident }: { cause: Cause; incident: IncidentDetail }) {
  return (
    <div className="candidate">
      <h3>
        {incident.candidates.length > 1 && <span className="label">Candidate</span>}
        {causeNames[cause]}
      </h3>
      <ul>
        {incident.evidence
          .filter((item) => item.cause === cause)
          .map((item, index) => (
            <li key={index}>
              <p>{item.description}</p>
              <p className="value">{item.value}</p>
              <p className="source">
                <Time at={item.at} />
                {item.source && (
                  <>
                    {' '}
                    · message {item.source.headerId} of <code>{item.source.topic}</code>
                  </>
                )}
              </p>
            </li>
          ))}
      </ul>
    </div>
  );
}

function Timeline({ incident }: { incident: IncidentDetail }) {
  const { mission, stoppedAt, openedAt, resolvedAt } = incident;
  const steps: { at: string; name: string; detail?: string | null }[] = [
    { at: stoppedAt, name: incident.stoppedEarlier ? 'Robot stopped, at this time or before' : 'Robot stopped' },
    { at: openedAt, name: 'Incident opened' },
  ];
  if (mission?.endedAt) steps.push({ at: mission.endedAt, name: missionEndings[mission.status], detail: mission.reason });
  if (resolvedAt) steps.push({ at: resolvedAt, name: 'Incident resolved' });
  steps.sort((a, b) => Date.parse(a.at) - Date.parse(b.at));

  return (
    <section aria-labelledby="timeline">
      <h2 id="timeline">Timeline</h2>
      <ol className="panel timeline">
        {steps.map((step) => (
          <li key={step.name}>
            <strong>{step.name}</strong>
            {step.detail && <p>{step.detail}</p>}
            <p className="source">
              <Time at={step.at} />
              {step.at !== stoppedAt && ` · ${formatFromStop((Date.parse(step.at) - Date.parse(stoppedAt)) / 1000)}`}
            </p>
          </li>
        ))}
        {!resolvedAt && (
          <li className="pending">
            <strong>Not resolved yet</strong>
            <p className="source">It resolves when the robot moves on or completes a mission.</p>
          </li>
        )}
      </ol>
    </section>
  );
}
