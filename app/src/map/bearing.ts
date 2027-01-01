import { useSyncExternalStore } from 'react';

let bearing = 0;
const listeners = new Set<() => void>();

/**
 * Which way is up on the map, in whole degrees from north. It changes many times a second while the
 * map is turned, so it lives outside the screen's state and only the compass draws again.
 */
export function setBearing(degrees: number) {
  const next = ((Math.round(degrees) % 360) + 360) % 360;
  if (next === bearing) return;
  bearing = next;
  listeners.forEach((listener) => listener());
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => void listeners.delete(listener);
};

export const useBearing = () => useSyncExternalStore(subscribe, () => bearing);
