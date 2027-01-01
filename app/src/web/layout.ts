import { useSyncExternalStore } from 'react';

/** Keep in step with web.css. */
export const ISLAND = { width: 384, gap: 16 };
const wide = window.matchMedia('(min-width: 760px)');

const subscribe = (listener: () => void) => {
  wide.addEventListener('change', listener);
  return () => wide.removeEventListener('change', listener);
};

/** Room for the island beside the map rather than over its lower half. */
export const isWide = () => wide.matches;
export const useWide = () => useSyncExternalStore(subscribe, isWide);
