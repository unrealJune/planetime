import type { Detail, TrailPoint } from './api';
import { distanceNm, type Position } from './geo';
import { wayAhead, wayBehind, waysOf } from './path';

/** How far along the way, in nautical miles, and how high, in feet. */
export type Height = [nm: number, ft: number];

/** How high a flight was along its way, and how high it will probably be on the rest of it. */
export interface Profile {
  seen: Height[][];
  /** Nobody has seen these, or not yet. */
  expected: Height[][];
  now: Height;
  /** From one end to the other. */
  length: number;
  top: number;
  filed: number | null;
  /** How far it is until it has to start down. Null when it has, and without a destination. */
  downIn: number | null;
}

/** Three degrees, as everybody comes down, and what an airliner climbs on average. */
const DOWN_FT = 318;
const UP_FT = 300;
/** Slower than this it is level. */
const LEVEL_FPM = 300;
/** Further along it has reached what it has filed, or won't. */
const STILL_CLIMBING_NM = 150;
/** Without a plan, where those of its kind go. */
const USUAL_FT: Partial<Record<string, number>> = {
  heavy: 36_000,
  jet: 36_000,
  regional: 34_000,
  turboprop: 22_000,
};
/** A shorter way is a dot, not a curve. */
const SHORTEST_NM = 15;

const long = (way: Position[]) =>
  way.slice(1).reduce((sum, point, i) => sum + distanceNm(way[i]!, point), 0);
const placeOf = ([lon, lat]: TrailPoint): Position => [lon, lat];

export function profileOf(detail: Detail | null): Profile | null {
  const a = detail?.aircraft;
  if (!detail || !a || a.onGround || a.altitude == null) return null;
  const { origin = null, destination = null } = detail.flight ?? {};
  const here: Position = [a.lon, a.lat];
  const { seen, unseen } = wayBehind(origin, detail.trail, waysOf(detail)?.before);
  const start = origin?.elevation ?? 0;

  const expected: Height[][] = [];
  const known: Height[][] = [];
  let at = 0;
  // Before the first piece there is a part that nobody saw only if it wasn't first heard at the airport.
  const late = unseen.length - Math.max(0, seen.length - 1);
  seen.forEach((piece, i) => {
    const gap = unseen[late > 0 ? i : i - 1];
    const heights = piece.map(([, , ft]) => ft ?? (i === 0 ? start : 0));
    if (gap) {
      const from: Height = [at, i === 0 ? start : known.at(-1)!.at(-1)![1]];
      const nm = long(gap.way);
      const to: Height = [at + nm, heights[0]!];
      const climb = (to[1] - from[1]) / UP_FT;
      expected.push(
        i === 0 && climb > 0 && climb < nm ? [from, [at + climb, to[1]], to] : [from, to]
      );
      at += nm;
    }
    known.push(
      piece.map((point, j): Height => {
        if (j > 0) at += distanceNm(placeOf(piece[j - 1]!), placeOf(point));
        return [at, heights[j]!];
      })
    );
  });

  const last = seen.at(-1)?.at(-1);
  if (last) at += distanceNm(placeOf(last), here);
  const now: Height = [at, a.altitude];
  if (known.length) known.at(-1)!.push(now);

  const filed = detail.plan?.filedAltitude || null;
  let [length, downIn]: [number, number | null] = [at, null];
  if (destination) {
    const end: Position = [destination.lon, destination.lat];
    const rest = detail.progress?.remainingNm ?? long(wayAhead(here, end, waysOf(detail)?.ahead));
    const rate = a.verticalRate ?? 0;
    const climbing = rate > LEVEL_FPM || (rate > -LEVEL_FPM && at < STILL_CLIMBING_NM && !!filed);
    const goal = climbing ? (filed ?? USUAL_FT[a.shape] ?? 0) : 0;
    const way = toCome(now, rest, destination.elevation ?? 0, Math.max(goal, a.altitude));
    expected.push(way);
    length = at + rest;
    downIn = way.length > 2 ? way.at(-2)![0] - at : null;
  }
  if (length < SHORTEST_NM) return null;
  const top = Math.max(...[...known, ...expected].flat().map(([, ft]) => ft));
  return { seen: known, expected, now, length, top, filed, downIn };
}

/** Up to where it is going, level, and down in time to land. On a short way there is nothing in between. */
function toCome([at, ft]: Height, rest: number, field: number, goal: number): Height[] {
  const end: Height = [at + rest, field];
  // Where a climb from here would meet the way down.
  const meet = (field + rest * DOWN_FT - ft) / (UP_FT + DOWN_FT);
  if (meet <= 0) return [[at, ft], end];
  const up = (goal - ft) / UP_FT;
  if (up >= meet) return [[at, ft], [at + meet, ft + meet * UP_FT], end];
  const down: Height = [at + rest - (goal - field) / DOWN_FT, goal];
  return up > 0 ? [[at, ft], [at + up, goal], down, end] : [[at, ft], down, end];
}

export interface ProfilePaint {
  /** What colors go with which altitudes, from the lowest. One of them paints all in the same. */
  ramp: [ft: number, color: string][];
  expected: string;
  ground: string;
  /** Around the dot, so that it stands out from the line. */
  behind: string;
}

const EDGE = 6;
const n = (value: number) => +value.toFixed(1);

/** The curve, as a picture. What there is to read about it is text beside it. */
export function profileSvg(
  { seen, expected, now, length, top, filed }: Profile,
  { width, height }: { width: number; height: number },
  paint: ProfilePaint,
  scale = 3
): string {
  const ceiling = Math.max(top, filed ?? 0, 5000);
  const floor = height - 1.5;
  const x = (nm: number) => EDGE + (nm / length) * (width - EDGE * 2);
  const y = (ft: number) => floor - (Math.max(0, ft) / ceiling) * (floor - EDGE);
  const line = (points: Height[]) => {
    const kept: [number, number][] = [];
    points.forEach(([nm, ft], i) => {
      const next: [number, number] = [x(nm), y(ft)];
      const before = kept.at(-1);
      // Nobody sees two points in the same place, and a long flight has hundreds.
      if (
        !before ||
        i === points.length - 1 ||
        Math.hypot(next[0] - before[0], next[1] - before[1]) > 0.8
      )
        kept.push(next);
    });
    return kept.map(([px, py]) => `${n(px)} ${n(py)}`).join('L');
  };
  const under = (points: Height[]) =>
    `M${n(x(points[0]![0]))} ${n(floor)}L${line(points)}L${n(x(points.at(-1)![0]))} ${n(floor)}Z`;
  const stops = paint.ramp
    .map(([ft, color]) => `<stop offset="${+(ft / 42_000).toFixed(3)}" stop-color="${color}"/>`)
    .join('');
  const color = `<linearGradient id="a" gradientUnits="userSpaceOnUse" x1="0" x2="0" y1="${n(y(0))}" y2="${n(floor - (42_000 / ceiling) * (floor - EDGE))}">${stops}</linearGradient>`;
  const drawn = seen.filter((points) => points.length > 1);
  return [
    `<svg xmlns="http://www.w3.org/2000/svg" width="${n(width * scale)}" height="${n(height * scale)}" viewBox="0 0 ${n(width)} ${n(height)}">`,
    `<defs>${color}</defs>`,
    `<path d="M0 ${n(floor)}H${n(width)}" stroke="${paint.ground}" stroke-width="1"/>`,
    ...drawn.map((points) => `<path d="${under(points)}" fill="url(#a)" fill-opacity=".2"/>`),
    ...expected.map(
      (points) =>
        `<path d="M${line(points)}" fill="none" stroke="${paint.expected}" stroke-width="2" stroke-dasharray="1.5 5" stroke-linecap="round" stroke-linejoin="round"/>`
    ),
    ...drawn.map(
      (points) =>
        `<path d="M${line(points)}" fill="none" stroke="url(#a)" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/>`
    ),
    `<circle cx="${n(x(now[0]))}" cy="${n(y(now[1]))}" r="4.5" fill="${colorOn(paint.ramp, now[1])}" stroke="${paint.behind}" stroke-width="2"/>`,
    '</svg>',
  ].join('');
}

/** The nearest color of the ramp: for a dot that is close enough. */
const colorOn = (ramp: ProfilePaint['ramp'], ft: number) =>
  ramp.reduce((best, each) => (Math.abs(each[0] - ft) < Math.abs(best[0] - ft) ? each : best))[1];
