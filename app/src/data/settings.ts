import { useSyncExternalStore } from 'react';

import type { Units } from '@/core/units';

import { HOME } from './home';
import { storage } from './storage';

export interface Settings {
  units: Units;
  /** The map is dark by default in both appearances: aircraft and trails glow on it. */
  mapTheme: 'dark' | 'light' | 'system';
  callsigns: boolean;
  ground: boolean;
  altitudeColors: boolean;
  serverUrl: string | null;
  view: { center: [number, number]; zoom: number } | null;
}

const DEFAULTS: Settings = {
  units: 'aviation',
  mapTheme: 'dark',
  callsigns: true,
  ground: true,
  altitudeColors: false,
  serverUrl: HOME ?? (process.env.EXPO_PUBLIC_SERVER_URL || null),
  view: null,
};
const KEY = 'settings.v1';

let current: Settings = (() => {
  try {
    return {
      ...DEFAULTS,
      ...JSON.parse(storage.get(KEY) ?? '{}'),
      ...(HOME && { serverUrl: HOME }),
    };
  } catch {
    return DEFAULTS;
  }
})();
const listeners = new Set<() => void>();

export const settings = {
  get: () => current,
  set(change: Partial<Settings>) {
    current = { ...current, ...change };
    storage.set(KEY, JSON.stringify(current));
    listeners.forEach((l) => l());
  },
};

export function useSettings(): Settings {
  return useSyncExternalStore((l) => {
    listeners.add(l);
    return () => listeners.delete(l);
  }, settings.get);
}
