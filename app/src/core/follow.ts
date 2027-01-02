import type { Position } from './geo';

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
