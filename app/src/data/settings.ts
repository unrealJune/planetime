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
  /** Where airliners usually fly, under those that do. */
  corridors: boolean;
  serverUrl: string | null;
}

const DEFAULTS: Settings = {
  units: 'aviation',
  mapTheme: 'dark',
  callsigns: true,
  ground: true,
  altitudeColors: true,
  corridors: false,
  serverUrl: HOME ?? (process.env.EXPO_PUBLIC_SERVER_URL || null),
};
const KEY = 'settings.v2';

/** The first version kept the colors off unless somebody found the switch, and that isn't a choice worth keeping. */
function first(): Partial<Settings> {
  const { units, mapTheme, callsigns, ground, serverUrl } = JSON.parse(
    storage.get('settings.v1') ?? '{}'
  );
  return Object.fromEntries(
    Object.entries({ units, mapTheme, callsigns, ground, serverUrl }).filter(([, v]) => v != null)
  );
}

let current: Settings = (() => {
  try {
    return {
      ...DEFAULTS,
      ...(JSON.parse(storage.get(KEY) ?? 'null') ?? first()),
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
