import { type Camera, movedAway, pointsBetween } from './follow';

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
