import { useEffect, useEffectEvent, useRef, useState } from 'react';
import { AppState } from 'react-native';

import type { Detail, Feed, Livery, Photo } from '@/core/api';
import { type Bounds, grow } from '@/core/geo';
import { Glide } from '@/core/glide';

import { SignedOut } from './auth';
import { type Client, HttpError } from './client';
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
/** What the server remembers costs nobody anything, so that question doesn't wait for the map to come to rest. */
const KNOWN_MS = 60;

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
  /** The place that has had a real answer. */
  const answered = useRef<string>(undefined);

  // Somewhere new: first what is known of it, at once, and then what is true.
  const showKnown = useEffectEvent(async (signal: AbortSignal) => {
    const sentAt = Date.now();
    const sky = await client.sky(grow(bounds!, 0.15), signal, true);
    if (signal.aborted || answered.current === key) return;
    learnClock(sky.now, sentAt);
    glide.update(sky.aircraft, serverNow());
  });
  useEffect(() => {
    if (!key || !client.remembers) return;
    const abort = new AbortController();
    // If it doesn't come, the real answer does.
    const timer = setTimeout(() => showKnown(abort.signal).catch(() => {}), KNOWN_MS);
    return () => {
      clearTimeout(timer);
      abort.abort();
    };
  }, [key, client]);

  useLoop(
    bounds &&
      (async (signal) => {
        const sentAt = Date.now();
        try {
          const within = grow(bounds, 0.15);
          const sky = await client.sky(within, signal);
          answered.current = key;
          learnClock(sky.now, sentAt);
          const now = serverNow();
          const complete = client.remembers && !sky.truncated && sky.feed.state !== 'down';
          glide.update(
            sky.aircraft,
            now,
            complete ? { within, askedAt: now - (Date.now() - sentAt) } : undefined
          );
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

interface Picture<T> {
  /** Undefined while looking, null when there is none. */
  about: T | null | undefined;
  /** What its image has to be asked for with. */
  headers: Record<string, string>;
}

function usePicture<T>(
  hex: string | null,
  on: boolean,
  find: (client: Client, hex: string, signal: AbortSignal) => Promise<T | null>
): Picture<T> {
  const client = useClient();
  const [found, setFound] = useState<Picture<T> & { hex: string }>();
  const look = useEffectEvent(find);
  useEffect(() => {
    if (!hex || !on) return;
    const abort = new AbortController();
    Promise.all([look(client, hex, abort.signal), client.headers()]).then(
      ([about, headers]) => !abort.signal.aborted && setFound({ hex, about, headers }),
      () => !abort.signal.aborted && setFound({ hex, about: null, headers: {} })
    );
    return () => abort.abort();
  }, [hex, on, client]);
  if (!on) return { about: null, headers: {} };
  return found?.hex === hex ? found : { about: undefined, headers: {} };
}

export function usePhoto(hex: string | null): Picture<Photo> {
  const on = useClient().info.features.photos;
  return usePicture(hex, on, (client, of, signal) => client.photo(of, signal));
}

export function useLivery(hex: string | null): Picture<Livery> {
  const on = useClient().info.features.liveries ?? false;
  return usePicture(hex, on, (client, of, signal) => client.livery(of, signal));
}
