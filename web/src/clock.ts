import { useEffect, useState } from 'react';

// The Date header has a resolution of one second and arrives late, so smaller differences are noise.
const TOLERANCE_MS = 3000;
let offset = 0;

export function observeServerTime(header: string | null) {
  const measured = Date.parse(header ?? '') - Date.now();
  if (Math.abs(measured - offset) > TOLERANCE_MS) offset = Math.abs(measured) > TOLERANCE_MS ? measured : 0;
}

export const serverNow = () => Date.now() + offset;

/** Never negative: the stop is measured by the clock of the robot, which may be ahead of the server. */
export const secondsSince = (time: string) => Math.max(0, (serverNow() - Date.parse(time)) / 1000);

export function useSecondsSince(time: string) {
  const [, tick] = useState(0);
  useEffect(() => {
    const timer = setInterval(() => tick((count) => count + 1), 1000);
    return () => clearInterval(timer);
  }, []);
  return secondsSince(time);
}
