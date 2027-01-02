import type { Aircraft } from './api';
import { type Bounds, type Position, project, turn, wrapLon } from './geo';

/**
 * Keeps aircraft moving between updates.
 *
 * The feed answers every several seconds at best, and an airliner covers a kilometer in that time. So
 * each aircraft flies on from its last fix along its track, and when a new fix lands, the gap
 * between where it was drawn and where it really is closes over a second or so, not in one jump.
 */
export const BLEND_MS = 1400;
/** Past this age a straight-line guess is no longer worth showing as movement: it holds still. */
export const COAST_MS = 45_000;
/** Past this age it starts to fade, so old data looks old. */
const FADE_FROM_MS = 40_000;
const FADE_FOR_MS = 50_000;
/** Then it goes. */
const DROP_MS = 100_000;
/** How far off a correction may be and still be flown, in degrees. Further is a different place: go there at once. */
const DRIFT = 0.15;
/** A guess may be a long way off, and it is the same aircraft all the same. */
const GUESS_DRIFT = 4;
/** A guess looks like one. */
export const GUESS_FRESHNESS = 0.55;

export interface Flyer {
  fix: Aircraft;
  /** Drawn minus true, at `fixedAt`. Decays to nothing. */
  dLon: number;
  dLat: number;
  dTrack: number;
  fixedAt: number;
  /** A complete answer no longer had it: it has landed or left. */
  gone?: boolean;
}

export interface Drawn {
  aircraft: Aircraft;
  position: Position;
  track: number;
  /** 1 fresh, falling to a quarter of that as the fix gets old. An estimate begins lower. */
  freshness: number;
}

const contains = ([w, s, e, n]: Bounds, lon: number, lat: number) =>
  lat >= s && lat <= n && (w <= e ? lon >= w && lon <= e : lon >= w || lon <= e);

/** When somebody last reported it. */
const heardAt = (a: Aircraft) => a.estimatedSince ?? a.positionAt;

/** Whether `next` says more about where the aircraft is than `old` does. */
function better(next: Aircraft, old: Aircraft, now: number): boolean {
  if (heardAt(next) !== heardAt(old)) return heardAt(next) > heardAt(old);
  // The same report, flown on by the server: no better than flying on from it here, until that stops.
  if (next.estimatedSince != null && old.estimatedSince == null)
    return now - old.positionAt > COAST_MS;
  return next.positionAt >= old.positionAt;
}

const ease = (t: number) => (t >= 1 ? 0 : (1 - t) ** 3);

export class Glide {
  private flyers = new Map<string, Flyer>();
  private listeners = new Set<() => void>();

  get size() {
    return this.flyers.size;
  }

  /**
   * Takes new fixes. `now` is the server's clock, as everywhere in this class. Aircraft missing from
   * the set stay: they may be outside the area asked for, and if they are gone they fade out. Unless
   * it is `all` there is in a box: then those missing from it aren't there any more.
   */
  update(aircraft: readonly Aircraft[], now: number, all?: { within: Bounds; askedAt: number }) {
    if (all) {
      const there = new Set(aircraft.map((a) => a.hex));
      for (const [hex, flyer] of this.flyers) {
        // What came in after the question was asked isn't missing from the answer.
        if (there.has(hex) || flyer.fixedAt > all.askedAt) continue;
        if (contains(all.within, ...this.at(flyer, now).position)) flyer.gone = true;
      }
    }
    for (const fix of aircraft) {
      const old = this.flyers.get(fix.hex);
      // An older fix than the one held (a slower request landing late) changes nothing.
      if (old && !better(fix, old.fix, now)) {
        old.gone = false;
        continue;
      }
      const was = old && this.at(old, now);
      const next: Flyer = { fix, dLon: 0, dLat: 0, dTrack: 0, fixedAt: now };
      if (was) {
        const is = this.at(next, now);
        const dLon = wrapLon(was.position[0] - is.position[0]);
        const dLat = was.position[1] - is.position[1];
        const drift = old.fix.estimatedSince != null ? GUESS_DRIFT : DRIFT;
        if (Math.abs(dLon) < drift && Math.abs(dLat) < drift) {
          next.dLon = dLon;
          next.dLat = dLat;
        }
        next.dTrack = turn(is.track, was.track);
      }
      this.flyers.set(fix.hex, next);
    }
    for (const [hex, { fix }] of this.flyers) {
      if (now - fix.positionAt > DROP_MS) this.flyers.delete(hex);
    }
    this.listeners.forEach((listener) => listener());
  }

  /** Says when new fixes have come in. */
  watch(listener: () => void) {
    this.listeners.add(listener);
    return () => void this.listeners.delete(listener);
  }

  get(hex: string, now: number): Drawn | null {
    const flyer = this.flyers.get(hex);
    return flyer ? this.at(flyer, now) : null;
  }

  /** Everything that is still there, or what was last seen of it `within` a box. */
  all(now: number, within?: Bounds | null): Drawn[] {
    const drawn: Drawn[] = [];
    for (const flyer of this.flyers.values()) {
      if (flyer.gone) continue;
      if (!within || contains(within, flyer.fix.lon, flyer.fix.lat))
        drawn.push(this.at(flyer, now));
    }
    return drawn;
  }

  /** Every aircraft as it is kept: for the layer on the phones, which flies them on by itself. */
  *kept(): Iterable<Readonly<Flyer>> {
    for (const flyer of this.flyers.values()) if (!flyer.gone) yield flyer;
  }

  clear() {
    this.flyers.clear();
  }

  private at({ fix, dLon, dLat, dTrack, fixedAt }: Flyer, now: number): Drawn {
    const age = Math.max(0, now - fix.positionAt);
    const left = ease((now - fixedAt) / BLEND_MS);
    const moving = fix.track != null && fix.speed != null && fix.speed > 2;
    const [lon, lat] = moving
      ? project([fix.lon, fix.lat], fix.track!, (fix.speed! * Math.min(age, COAST_MS)) / 3_600_000)
      : [fix.lon, fix.lat];
    return {
      aircraft: fix,
      position: [wrapLon(lon + dLon * left), lat + dLat * left],
      track: ((fix.track ?? 0) + dTrack * left + 360) % 360,
      freshness:
        (fix.estimatedSince != null ? GUESS_FRESHNESS : 1) *
        (1 - 0.75 * Math.max(0, Math.min(1, (age - FADE_FROM_MS) / FADE_FOR_MS))),
    };
  }
}

/**
 * How often to redraw: often enough that the fastest aircraft moves about a point each time, and no more. After each
 * redraw the map is busy for a third of a second placing labels, so this decides whether a phone stays cool. Zoomed
 * out, a jet crosses a point in several seconds.
 */
export function frameInterval(zoom: number, lat: number): number {
  const metersPerPoint = (78_271.5 * Math.cos((lat * Math.PI) / 180)) / 2 ** zoom;
  const pointsPerSecond = 250 / metersPerPoint;
  return Math.round(Math.max(66, Math.min(5000, 1000 / pointsPerSecond)));
}
