import { type Camera, frame, movedAway, pointsBetween } from './follow';
import { boundsOf, greatCircle, type Position } from './geo';

const at: Camera = { center: [-84.5, 39.1], zoom: 8, bearing: 0 };
const WIDTH = 390;

describe('following', () => {
  it('measures in points, also across the date line', () => {
    // At zoom 0 the world is 512 points wide.
    expect(pointsBetween([0, 0], [90, 0], 0)).toBeCloseTo(128);
    expect(pointsBetween([179, 0], [-179, 0], 0)).toBeCloseTo((512 * 2) / 360);
  });

  it('ends when somebody drags the map away', () => {
    expect(movedAway(at, { ...at, center: [-84.1, 39.1] }, WIDTH)).toBe(true);
  });

  it('goes on while they zoom or turn, wherever their fingers are', () => {
    expect(movedAway(at, { ...at, center: [-83, 38], zoom: 6.5 }, WIDTH)).toBe(false);
    expect(movedAway(at, { ...at, center: [-84.1, 39.1], bearing: 350 }, WIDTH)).toBe(false);
  });

  it('goes on after a touch that hardly moved it', () => {
    expect(movedAway(at, { ...at, center: [-84.49, 39.1] }, WIDTH)).toBe(false);
  });
});

describe('showing a whole route', () => {
  const room = {
    width: 411,
    height: 914,
    covered: { top: 172, right: 48, bottom: 406, left: 48 },
  };
  /** Where a place is on the screen. */
  const placed = ({ center, zoom }: Camera, [lon, lat]: Position) => {
    const size = 512 * 2 ** zoom;
    const down = (φ: number) =>
      ((1 - Math.asinh(Math.tan((φ * Math.PI) / 180)) / Math.PI) / 2) * size;
    const east = ((((lon - center[0] + 180) % 360) + 360) % 360) - 180;
    return [room.width / 2 + (east / 360) * size, room.height / 2 + down(lat) - down(center[1])];
  };
  const shown = (from: Position, to: Position) => {
    const path = greatCircle(from, to);
    const camera = frame(boundsOf(path), room, 0.5);
    return { camera, points: path.map((p) => placed(camera, p)) };
  };

  it('fits a short one between the search bar and the sheet', () => {
    const { points } = shown([-84.67, 39.05], [-81.31, 28.43]);
    for (const [x, y] of points) {
      expect(x).toBeGreaterThanOrEqual(47.9);
      expect(x).toBeLessThanOrEqual(411 - 47.9);
      expect(y).toBeGreaterThanOrEqual(171.9);
      expect(y).toBeLessThanOrEqual(914 - 405.9);
    }
  });
  it.each<[string, Position, Position]>([
    ['Tokyo to Frankfurt', [140.39, 35.76], [8.57, 50.03]],
    ['Seoul to Boston', [126.45, 37.46], [-71.01, 42.36]],
    ['New York to London', [-73.78, 40.64], [-0.46, 51.47]],
  ])('keeps %s in sight, and the edges of the world out of it', (_, from, to) => {
    const { camera, points } = shown(from, to);
    const [, top] = placed(camera, [0, 85.0511]);
    const [, bottom] = placed(camera, [0, -85.0511]);
    expect(top).toBeLessThan(0.1);
    expect(bottom).toBeGreaterThan(913.9);
    const highest = Math.min(...points.map(([, y]) => y!));
    // The search bar ends at 114. Only a route past the pole may touch it, with the map as far down as it goes.
    if (top! < -0.1) expect(highest).toBeGreaterThan(114);
    expect(highest).toBeGreaterThan(83);
    expect(Math.max(...points.map(([, y]) => y!))).toBeLessThan(914 - 374);
  });
});
