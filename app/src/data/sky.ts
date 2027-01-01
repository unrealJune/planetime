import { useEffect, useRef, useState } from 'react';
import { AppState } from 'react-native';

import type { Detail, Feed, Photo } from '@/core/api';
import { type Bounds, grow } from '@/core/geo';
import { Glide } from '@/core/glide';

import { SignedOut } from './auth';
import { HttpError } from './client';
import { useClient, useSession } from './session';
import { sinceLaunch } from './telemetry';

/** The server's clock, as far as the last answer told us. Phones are often seconds out. */
let skew = 0;
export const serverNow = () => Date.now() + skew;
function learnClock(now: number, sentAt: number) {
  const roundTrip = Date.now() - sentAt;
  const next = now + roundTrip / 2 - Date.now();
  // Small differences are network jitter: letting them through would make aircraft twitch.
  if (Math.abs(next - skew) > 400) skew = next;
}

const RETRY_MS = 8000;
const SETTLE_MS = 350;

export type Trouble = 'offline' | null;

/** Runs `tick` now and then again after however long it says, while the app is in front. */
function useLoop(
  tick: ((signal: AbortSignal) => Promise<number>) | null,
  deps: unknown[],
  delay = 0
) {
  const latest = useRef(tick);
  useEffect(() => {
    latest.current = tick;
  });
  const on = tick != null;
  useEffect(() => {
    if (!on) return;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let abort: AbortController | null = null;
    const run = async () => {
      clearTimeout(timer);
      abort?.abort();
      const mine = (abort = new AbortController());
      const wait = await latest.current!(mine.signal).catch(() => RETRY_MS);
      if (!mine.signal.aborted) timer = setTimeout(run, wait);
    };
    const stop = () => {
      clearTimeout(timer);
      abort?.abort();
    };
    timer = setTimeout(run, delay);
    const sub = AppState.addEventListener('change', (s) => (s === 'active' ? void run() : stop()));
    return () => {
      stop();
      sub.remove();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [on, ...deps]);
}

/** Polls what flies in `bounds` into a Glide that lives as long as the screen. */
export function useSky(bounds: Bounds | null) {
  const client = useClient();
  const { expired, refused } = useSession();
  const [glide] = useState(() => new Glide());
  const [feed, setFeed] = useState<Feed | null>(null);
  const [trouble, setTrouble] = useState<Trouble>(null);
  const key = bounds?.map((v) => v.toFixed(2)).join();

  useLoop(
    bounds &&
      (async (signal) => {
        const sentAt = Date.now();
        try {
          const sky = await client.sky(grow(bounds, 0.15), signal);
          learnClock(sky.now, sentAt);
          glide.update(sky.aircraft, serverNow());
          if (sky.aircraft.length)
            sinceLaunch('sky.first_aircraft', { aircraft: sky.aircraft.length });
          setFeed(sky.feed);
          setTrouble(null);
          return sky.refreshAfterMs;
        } catch (error) {
          if (signal.aborted) return RETRY_MS;
          if (error instanceof SignedOut || (error instanceof HttpError && error.status === 401))
            expired();
          else if (error instanceof HttpError && error.status === 403) refused();
          else setTrouble('offline');
          return RETRY_MS;
        }
      }),
    [key, client],
    SETTLE_MS
  );
  return { glide, feed, trouble };
}

/** One aircraft, kept up to date while it is open. */
export function useDetail(hex: string | null, glide: Glide) {
  const client = useClient();
  const [detail, setDetail] = useState<Detail | null>(null);
  const [lost, setLost] = useState(false);

  useLoop(
    hex == null
      ? null
      : async (signal) => {
          const sentAt = Date.now();
          try {
            const next = await client.detail(hex, signal);
            if (signal.aborted) return RETRY_MS;
            learnClock(next.now, sentAt);
            glide.update([next.aircraft], serverNow());
            setDetail(next);
            setLost(false);
            return next.refreshAfterMs;
          } catch (error) {
            if (!signal.aborted && error instanceof HttpError && error.status === 404)
              setLost(true);
            return RETRY_MS;
          }
        },
    [hex, client]
  );
  // The last aircraft's detail must never show under the next one's name.
  const mine = detail?.aircraft.hex === hex ? detail : null;
  return { detail: mine, lost: lost && hex != null };
}

/** Undefined while looking, null when there is none. */
export function usePhoto(hex: string | null): {
  photo: Photo | null | undefined;
  headers: Record<string, string>;
} {
  const client = useClient();
  const [found, setFound] = useState<{
    hex: string;
    photo: Photo | null;
    headers: Record<string, string>;
  }>();
  useEffect(() => {
    if (!hex || !client.info.features.photos) return;
    const abort = new AbortController();
    Promise.all([client.photo(hex, abort.signal), client.headers()]).then(
      ([photo, headers]) => !abort.signal.aborted && setFound({ hex, photo, headers }),
      () => !abort.signal.aborted && setFound({ hex, photo: null, headers: {} })
    );
    return () => abort.abort();
  }, [hex, client]);
  if (!client.info.features.photos) return { photo: null, headers: {} };
  return found?.hex === hex ? found : { photo: undefined, headers: {} };
}
