import { type Bounds, type Position, wrapLon } from './geo';

export interface Camera {
  center: Position;
  zoom: number;
  bearing: number;
}

/** Map points between two places at a zoom, closely enough to tell a drag from a wobble. */
export function pointsBetween(a: Position, b: Position, zoom: number): number {
  const perDegree = (512 * 2 ** zoom) / 360;
  const east = ((((b[0] - a[0] + 180) % 360) + 360) % 360) - 180;
  return Math.hypot(
    east * perDegree,
    ((b[1] - a[1]) * perDegree) / Math.cos((b[1] * Math.PI) / 180)
  );
}

/**
 * Whether somebody's own movement of the map means that they want to look somewhere else than at the aircraft they
 * are following. Dragging does. Zooming and turning don't, although they shift the middle a little as well.
 */
export function movedAway(from: Camera, to: Camera, width: number): boolean {
  if (Math.abs(to.zoom - from.zoom) > 0.02) return false;
  const turned = Math.abs(((to.bearing - from.bearing + 540) % 360) - 180);
  if (turned > 1) return false;
  return pointsBetween(from.center, to.center, to.zoom) > width * 0.06;
}

export interface Room {
  width: number;
  height: number;
  /** What bars and sheets cover of it. */
  covered: { top: number; right: number; bottom: number; left: number };
}

/** Down from the north edge of the map, as a part of its height. */
const down = (lat: number) => {
  const φ = (lat * Math.PI) / 180;
  return (1 - Math.log(Math.tan(φ) + 1 / Math.cos(φ)) / Math.PI) / 2;
};
const latitudeAt = (y: number) => (Math.atan(Math.sinh(Math.PI * (1 - 2 * y))) * 180) / Math.PI;

/**
 * Where to look from, to have all of `bounds` in the part of the screen that is free, with north up. The phones' maps do
 * this themselves, but far out they keep the edge of the world off the screen without minding what is covered, and a
 * route near the pole ends up under the search bar.
 */
export function frame([w, s, e, n]: Bounds, room: Room, furthestOut: number): Camera {
  const { top, right, bottom, left } = room.covered;
  const [free, tall] = [room.width - left - right, room.height - top - bottom];
  const [north, south] = [down(n), down(s)];
  const world = Math.min(
    free / Math.max((e - w) / 360, 1e-6),
    tall / Math.max(south - north, 1e-6)
  );
  // The map is never lower than the screen.
  const least = Math.max(Math.log2(room.height / 512), furthestOut);
  const zoom = Math.max(least, Math.min(Math.log2(world / 512), 12));
  const size = 512 * 2 ** zoom;

  const x = (w + e) / 2 + ((room.width / 2 - (left + free / 2)) / size) * 360;
  const half = room.height / 2 / size;
  const y = (north + south) / 2 + (room.height / 2 - (top + tall / 2)) / size;
  return {
    center: [wrapLon(x), latitudeAt(Math.max(half, Math.min(1 - half, y)))],
    zoom,
    bearing: 0,
  };
}
