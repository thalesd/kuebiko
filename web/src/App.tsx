import { useEffect, useRef, useState } from 'react';
import { IncidentPage } from './IncidentPage';
import { useLive, useLiveState } from './live';
import { Overview } from './Overview';
import { Link, useLocation } from './router';
import { NotFound } from './ui';

const connectionNames = { connecting: 'Connecting', live: 'Live', lost: 'Disconnected' };

export function App() {
  const { pathname } = useLocation();
  const { status } = useLiveState();
  const incidentId = /^\/incidents\/([^/]+)\/?$/.exec(pathname)?.[1];
  useFocusOnNavigation(pathname);

  return (
    <>
      <header className="top">
        <Link href="/" className="brand">
          Kuebiko
        </Link>
        <span className={`connection ${status}`}>{connectionNames[status]}</span>
      </header>
      <div role="status">
        {status === 'lost' && (
          <p className="banner">
            <strong>Connection lost.</strong> The data below may be out of date. Reconnecting…
          </p>
        )}
      </div>
      <OpenedIncidentAnnouncer />
      <main>
        {pathname === '/' ? (
          <Overview />
        ) : incidentId ? (
          <IncidentPage key={incidentId} id={incidentId} />
        ) : (
          <NotFound what="page" />
        )}
      </main>
    </>
  );
}

/** Without this, a screen reader stays silent and the focus is lost when the page changes. */
function useFocusOnNavigation(pathname: string) {
  const previous = useRef(pathname);
  useEffect(() => {
    if (previous.current === pathname) return;
    previous.current = pathname;
    document.querySelector('h1')?.focus();
  }, [pathname]);
}

/** Only the opening of an incident is announced: every other change can wait until the user looks for it. */
function OpenedIncidentAnnouncer() {
  const live = useLive();
  const [message, setMessage] = useState('');
  useEffect(
    () =>
      live.onEvent((event) => {
        if (event.type === 'incidentOpened') setMessage(`Robot ${event.incident.robotId} stopped. An incident was opened.`);
      }),
    [live],
  );
  return (
    <div role="status" className="visually-hidden">
      {message}
    </div>
  );
}
