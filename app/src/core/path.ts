import type { Airport, TrailPoint } from './api';
import { distanceNm, greatCircle, type Position } from './geo';

/** Recorded points are a few minutes apart at most. After a longer silence nobody saw where it went. */
const SILENCE_MS = 20 * 60_000;
const SILENCE_NM = 60;
/** First heard this close to the airport, it has only just left. */
const LEFT_NM = 10;

export interface Behind {
  /** What was seen, in one piece for each time somebody was listening. */
  seen: TrailPoint[][];
  /** What lies between, the shortest way: from the airport to where it was first heard, and over every silence. */
  unseen: Position[][];
}

/** The way an aircraft has come. On a long flight most of it is usually over places without a receiver. */
export function wayBehind(origin: Airport | null, trail: TrailPoint[]): Behind {
  const first = trail[0];
  if (!first) return { seen: [], unseen: [] };
  const seen: TrailPoint[][] = [[first]];
  const unseen: Position[][] = [];

  const start: Position = [first[0], first[1]];
  const from: Position | null = origin && [origin.lon, origin.lat];
  if (from && distanceNm(from, start) > LEFT_NM) unseen.push(greatCircle(from, start));

  for (let i = 1; i < trail.length; i++) {
    const [a, b] = [trail[i - 1]!, trail[i]!];
    const [p, q]: Position[] = [
      [a[0], a[1]],
      [b[0], b[1]],
    ];
    if (b[3] - a[3] > SILENCE_MS && distanceNm(p!, q!) > SILENCE_NM) {
      unseen.push(greatCircle(p!, q!));
      seen.push([b]);
    } else seen.at(-1)!.push(b);
  }
  return { seen, unseen };
}
