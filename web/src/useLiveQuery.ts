import { useCallback, useEffect, useRef, useState } from 'react';
import { get, NotFoundError } from './api';
import { useLive, useLiveState, type LiveEvent } from './live';

const MIN_INTERVAL_MS = 2000;
const RETRY_MS = 5000;

interface Options<T> {
  /** Applies an event to the data. Must return the same object when the event changes nothing. */
  apply?: (data: T, event: LiveEvent) => T;
  /** Whether the event changes something that only the REST API can tell. */
  refetchOn?: (event: LiveEvent) => boolean;
}

/**
 * Data from the REST API kept current by live events. The functions in the options must be stable.
 * After a failure, the previous data stays and the request is repeated until it works.
 */
export function useLiveQuery<T>(url: string, { apply, refetchOn }: Options<T>) {
  const live = useLive();
  const { connections } = useLiveState();
  const [state, setState] = useState<{ url?: string; data?: T; error?: Error }>({});
  const actions = useRef({ refetch() {}, retry() {} });

  useEffect(() => {
    const abort = new AbortController();
    let inFlight = false;
    let again = false;
    let startedAt = 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let sinceRequest: LiveEvent[] = [];

    async function load() {
      clearTimeout(timer);
      timer = undefined;
      inFlight = true;
      again = false;
      startedAt = Date.now();
      sinceRequest = [];
      let failed = false;
      try {
        const answer = await get<T>(url, abort.signal);
        if (abort.signal.aborted) return;
        // The answer may be older than the events that arrived while it was on its way.
        const data = apply ? sinceRequest.reduce(apply, answer) : answer;
        setState({ url, data });
      } catch (error) {
        if (abort.signal.aborted) return;
        failed = !(error instanceof NotFoundError);
        setState((previous) => ({ ...previous, error: error as Error }));
      }
      inFlight = false;
      if (failed) schedule(RETRY_MS);
      else if (again) refetch();
    }

    function schedule(delay: number) {
      timer ??= setTimeout(load, delay);
    }

    function refetch() {
      if (inFlight) again = true;
      else schedule(Math.max(0, startedAt + MIN_INTERVAL_MS - Date.now()));
    }

    actions.current = { refetch, retry: () => void (inFlight || load()) };
    const unsubscribe = live.onEvent((event) => {
      if (apply) {
        if (inFlight) sinceRequest.push(event);
        setState((previous) => {
          const data = previous.data && apply(previous.data, event);
          return data === previous.data ? previous : { ...previous, data };
        });
      }
      if (refetchOn?.(event)) refetch();
    });
    void load();
    return () => {
      abort.abort();
      clearTimeout(timer);
      unsubscribe();
    };
  }, [live, connections, url, apply, refetchOn]);

  return {
    data: state.data,
    error: state.error,
    /** The data shown, if any, belongs to a previous URL. */
    outdated: state.url !== url,
    /** At most one request at a time and one every two seconds. */
    refetch: useCallback(() => actions.current.refetch(), []),
    retry: useCallback(() => actions.current.retry(), []),
  };
}
