import type { Airport, Detail, TrailPoint } from './api';
import { distanceNm, greatCircle, type Position, unwrap, wrapLon } from './geo';

/** Recorded points are a few minutes apart at most. After a longer silence nobody saw where it went. */
const SILENCE_MS = 20 * 60_000;
const SILENCE_NM = 60;
/** First heard this close to the airport, it has only just left. */
const LEFT_NM = 10;
/** Lower than this it was first heard while it climbed out, so nothing is missing. */
const CLIMBING_FT = 10_000;
/** How much of a way without a beginning fades in, and in how many steps. */
const FADE_NM = 80;
const FADE_PART = 0.4;
const FADE_STEPS = 12;

/** A way nobody saw, and how high it was where somebody did. */
export interface Unseen {
  way: Position[];
  altitude: number | null;
}

export interface Behind {
  /** What was seen, in one piece for each time somebody was listening. */
  seen: TrailPoint[][];
  /**
   * What lies between: from the airport to where it was first heard, the way flights usually take if that is known and
   * else the shortest, and the shortest over every silence.
   */
  unseen: Unseen[];
  /** It begins in the middle of the sky, and nobody knows where it came from. */
  open: boolean;
}

/** The way an aircraft has come. On a long flight most of it is usually over places without a receiver. */
export function wayBehind(
  origin: Airport | null,
  trail: TrailPoint[],
  before: Position[] = []
): Behind {
  const first = trail[0];
  if (!first) return { seen: [], unseen: [], open: false };
  const seen: TrailPoint[][] = [[first]];
  const unseen: Unseen[] = [];

  const start: Position = [first[0], first[1]];
  const from: Position | null = origin && [origin.lon, origin.lat];
  if (from && distanceNm(from, start) > LEFT_NM)
    unseen.push({
      // The trail may have grown at its beginning since. The two have to meet.
      way: before.length > 1 ? unwrap([...before.slice(0, -1), start]) : greatCircle(from, start),
      altitude: first[2],
    });

  for (let i = 1; i < trail.length; i++) {
    const [a, b] = [trail[i - 1]!, trail[i]!];
    const [p, q]: Position[] = [
      [a[0], a[1]],
      [b[0], b[1]],
    ];
    if (b[3] - a[3] > SILENCE_MS && distanceNm(p!, q!) > SILENCE_NM) {
      unseen.push({ way: greatCircle(p!, q!), altitude: b[2] });
      seen.push([b]);
    } else seen.at(-1)!.push(b);
  }
  return { seen, unseen, open: !from && (first[2] ?? 0) >= CLIMBING_FT };
}

/** Ways that somebody has flown before, for the parts of a flight that nobody has seen. */
export interface Ways {
  /** From the origin to where it was first heard. */
  before: Position[];
  /** From the aircraft to the destination. */
  ahead: Position[];
}

/** How earlier flights between the two airports went, and where too few did, along the corridors that others take. */
export function waysOf(detail: Pick<Detail, 'usual' | 'corridor'> | null): Ways | null {
  const { before = [], ahead = [] } = detail?.usual ?? {};
  const on = ahead.length > 1 ? ahead : (detail?.corridor ?? []);
  return before.length || on.length ? { before, ahead: on } : null;
}

/** The way still to go: as flights usually go from here if that is known, else the shortest. */
export function wayAhead(from: Position, to: Position, usual: Position[] = []): Position[] {
  if (usual.length < 2) return greatCircle(from, to);
  // It began where the aircraft was when the server answered. What it has passed since is not ahead any more.
  let next = 1;
  while (next < usual.length - 1 && passed(from, usual[next - 1]!, usual[next]!)) next++;
  return unwrap([from, ...usual.slice(next)]);
}

/** Whether `at` is beyond `b`, on the way there from `a`. */
function passed(at: Position, a: Position, b: Position): boolean {
  const narrow = Math.cos((b[1] * Math.PI) / 180);
  const [x, y] = [wrapLon(b[0] - a[0]) * narrow, b[1] - a[1]];
  return wrapLon(at[0] - b[0]) * narrow * x + (at[1] - b[1]) * y >= 0;
}

/** A piece of the way, to be drawn in one color. Strength is 1 where it isn't fading. */
export interface Piece {
  from: TrailPoint;
  to: TrailPoint;
  strength: number;
}

/**
 * The pieces between points. An open way comes out of nothing over its first miles, so that it doesn't look as if the
 * flight had begun there. The longitudes must run on over the date line.
 */
export function pieces(points: TrailPoint[], open: boolean): Piece[] {
  const between = points.slice(1).map((to, i) => ({ from: points[i]!, to, strength: 1 }));
  if (!open) return between;
  const long = ({ from, to }: Piece) => distanceNm([from[0], from[1]], [to[0], to[1]]);
  const all = between.reduce((sum, piece) => sum + long(piece), 0);
  const fade = Math.min(FADE_NM, all * FADE_PART);
  if (fade <= 0) return between;

  let gone = 0;
  return between.flatMap((piece) => {
    const length = long(piece);
    const start = gone;
    gone += length;
    if (start >= fade) return [piece];
    // What lies in the fade is cut at its steps, and the rest stays in one piece.
    const step = fade / FADE_STEPS;
    const cuts = [start];
    for (
      let at = (Math.floor(start / step) + 1) * step;
      at < Math.min(gone, fade + 1e-9);
      at += step
    )
      cuts.push(at);
    cuts.push(gone);
    const at = (way: number): TrailPoint => {
      const t = length ? (way - start) / length : 1;
      if (t <= 0) return piece.from;
      if (t >= 1) return piece.to;
      const [a, b] = [piece.from, piece.to];
      return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, b[2], a[3] + (b[3] - a[3]) * t];
    };
    return cuts.slice(1).flatMap((end, i) => {
      const begin = cuts[i]!;
      if (end - begin < 1e-6) return [];
      return [{ from: at(begin), to: at(end), strength: Math.min(1, (begin + end) / 2 / fade) }];
    });
  });
}
