/** Spherical geometry, good to well under the width of an aircraft icon. Positions are [lon, lat]. */
export type Position = [number, number];

const RAD = Math.PI / 180;
/** One degree of latitude is 60 nautical miles. */
export const NM_PER_RADIAN = (180 * 60) / Math.PI;

export function wrapLon(lon: number): number {
  return ((((lon + 180) % 360) + 360) % 360) - 180;
}

export function distanceNm([lon1, lat1]: Position, [lon2, lat2]: Position): number {
  const dLat = (lat2 - lat1) * RAD;
  const dLon = (lon2 - lon1) * RAD;
  const a =
    Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * RAD) * Math.cos(lat2 * RAD) * Math.sin(dLon / 2) ** 2;
  return 2 * Math.asin(Math.min(1, Math.sqrt(a))) * NM_PER_RADIAN;
}

/** Where you are after `nm` on `track` from `from`. */
export function project([lon, lat]: Position, track: number, nm: number): Position {
  const d = nm / NM_PER_RADIAN;
  const t = track * RAD;
  const φ = lat * RAD;
  const sinφ2 = Math.sin(φ) * Math.cos(d) + Math.cos(φ) * Math.sin(d) * Math.cos(t);
  const λ2 =
    lon * RAD +
    Math.atan2(Math.sin(t) * Math.sin(d) * Math.cos(φ), Math.cos(d) - Math.sin(φ) * sinφ2);
  return [wrapLon(λ2 / RAD), Math.asin(Math.max(-1, Math.min(1, sinφ2))) / RAD];
}

/**
 * Points along the great circle from `a` to `b`, including both. Longitudes run on past ±180
 * instead of wrapping, so a line across the Pacific is drawn across it, not round the world.
 */
export function greatCircle(a: Position, b: Position): Position[] {
  const nm = distanceNm(a, b);
  const steps = Math.max(1, Math.min(96, Math.ceil(nm / 40)));
  const d = nm / NM_PER_RADIAN;
  if (d < 1e-6) return [a, b];
  const [λ1, φ1, λ2, φ2] = [a[0] * RAD, a[1] * RAD, b[0] * RAD, b[1] * RAD];
  const points: Position[] = [];
  let last = a[0];
  for (let i = 0; i <= steps; i++) {
    const f = i / steps;
    const A = Math.sin((1 - f) * d) / Math.sin(d);
    const B = Math.sin(f * d) / Math.sin(d);
    const x = A * Math.cos(φ1) * Math.cos(λ1) + B * Math.cos(φ2) * Math.cos(λ2);
    const y = A * Math.cos(φ1) * Math.sin(λ1) + B * Math.cos(φ2) * Math.sin(λ2);
    const z = A * Math.sin(φ1) + B * Math.sin(φ2);
    let lon = Math.atan2(y, x) / RAD;
    while (lon - last > 180) lon -= 360;
    while (lon - last < -180) lon += 360;
    last = lon;
    points.push([lon, Math.atan2(z, Math.hypot(x, y)) / RAD]);
  }
  return points;
}

/** `to - from` the short way round, in -180..180. */
export function turn(from: number, to: number): number {
  return ((((to - from + 180) % 360) + 360) % 360) - 180;
}

export type Bounds = [west: number, south: number, east: number, north: number];

/** `bounds` grown by `margin` of its own size on each side. */
export function grow([w, s, e, n]: Bounds, margin: number): Bounds {
  const dx = (e - w) * margin;
  const dy = (n - s) * margin;
  if (e - w + dx * 2 >= 360) return [-180, Math.max(-85, s - dy), 180, Math.min(85, n + dy)];
  return [wrapLon(w - dx), Math.max(-85, s - dy), wrapLon(e + dx), Math.min(85, n + dy)];
}

/** How many degrees from west to east, also over the date line. */
export const width = ([w, , e]: Bounds) => (e >= w ? e - w : e - w + 360);

/** Whether one box lies in another, which may be written with other turns of the globe. */
export function isWithin(inner: Bounds, outer: Bounds): boolean {
  const from = (((inner[0] - outer[0]) % 360) + 360) % 360;
  const round = width(outer) >= 360 || from + width(inner) <= width(outer);
  return round && inner[1] >= outer[1] && inner[3] <= outer[3];
}

/** Longitudes that run on past ±180, so that a line over the date line is not drawn round the world. */
export function unwrap(points: readonly Position[]): Position[] {
  let last = points[0]?.[0] ?? 0;
  return points.map(([lon, lat]) => {
    last += wrapLon(lon - last);
    return [last, lat];
  });
}

/** The smallest box round `points`. */
export function boundsOf(points: Position[]): Bounds {
  let [w, s, e, n] = [Infinity, Infinity, -Infinity, -Infinity];
  for (const [lon, lat] of points) {
    w = Math.min(w, lon);
    e = Math.max(e, lon);
    s = Math.min(s, lat);
    n = Math.max(n, lat);
  }
  return [w, s, e, n];
}
