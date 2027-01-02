import { useEffect, useRef, useState } from 'react';

import type { Corridors } from '@/core/api';
import { type Bounds, grow, isWithin, width } from '@/core/geo';

import { useClient } from './session';
import { useSettings } from './settings';

const SETTLE_MS = 350;
/** They change over days. */
const GOOD_MS = 15 * 60_000;
/** Zoomed in this much since they were fetched, there are more of them to see, and finer ones. */
const FINER = 4;
const ROOM = 0.5;

/** Where airliners usually fly, for the map. Null while that is switched off. */
export function useCorridors(bounds: Bounds | null): Corridors | null {
  const client = useClient();
  const { corridors: wanted } = useSettings();
  const on = wanted && client.info.features.corridors === true;
  const [corridors, setCorridors] = useState<Corridors | null>(null);
  const have = useRef<{ within: Bounds; at: number; client: typeof client }>(null);

  useEffect(() => {
    if (!on || !bounds) return;
    const old = have.current;
    if (
      old?.client === client &&
      Date.now() - old.at < GOOD_MS &&
      isWithin(bounds, old.within) &&
      width(old.within) <= width(bounds) * FINER
    )
      return;
    const abort = new AbortController();
    const timer = setTimeout(async () => {
      const within = grow(bounds, ROOM);
      // Without them the map is as good as before, and the next move asks again.
      const found = await client.corridors(within, abort.signal).catch(() => null);
      if (!found || abort.signal.aborted) return;
      have.current = { within, at: Date.now(), client };
      setCorridors(found);
    }, SETTLE_MS);
    return () => {
      clearTimeout(timer);
      abort.abort();
    };
  }, [on, bounds, client]);

  return on ? corridors : null;
}
