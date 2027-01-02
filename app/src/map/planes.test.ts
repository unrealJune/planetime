import type { Aircraft } from '@/core/api';
import { Glide } from '@/core/glide';

jest.mock('expo', () => ({ requireNativeModule: () => ({}) }));
jest.mock('@/data/sky', () => ({ serverNow: () => 0 }));
jest.mock('@/data/settings', () => ({ useSettings: () => ({}) }));

// eslint-disable-next-line import/first
import { colorAt, type MapPalette } from './palette';
// eslint-disable-next-line import/first
import { pack } from './planes';
// eslint-disable-next-line import/first
import { SHAPES } from '../../modules/planetime-planes';

const NOW = 1_800_000_000_000;
const plane = (over: Partial<Aircraft>): Aircraft => ({
  hex: 'a00001',
  callsign: 'DAL1',
  registration: null,
  typeCode: null,
  shape: 'heavy',
  lat: 40,
  lon: -80,
  track: 90,
  altitude: 35_000,
  onGround: false,
  speed: 450,
  verticalRate: 0,
  positionAt: NOW,
  emergency: null,
  military: false,
  ...over,
});
const COLUMNS = 13;
const never = () => false;

test('an aircraft is a row of numbers', () => {
  const glide = new Glide();
  glide.update([plane({})], NOW);
  const { rows, count } = pack(glide, () => 0x112233, never);
  expect(count).toBe(1);
  expect([...rows.slice(0, COLUMNS)]).toEqual([
    -80,
    40,
    90,
    450,
    NOW,
    NOW,
    0,
    0,
    0,
    0x112233,
    1,
    SHAPES.indexOf('heavy'),
    35_000,
  ]);
});

test('an outline of its own wins, and one that the app does not know yet is the kind it belongs to', () => {
  const drawnAs = (over: Partial<Aircraft>) => {
    const glide = new Glide();
    glide.update([plane(over)], NOW);
    return SHAPES[pack(glide, () => 0, never).rows[11]!];
  };
  expect(drawnAs({ outline: 'b787' })).toBe('b787');
  expect(drawnAs({ outline: null })).toBe('heavy');
  expect(drawnAs({ outline: 'from next year' })).toBe('heavy');
});

test('a correction is handed over, so that the layer can fly it', () => {
  const glide = new Glide();
  glide.update([plane({ speed: 0 })], NOW);
  glide.update([plane({ speed: 0, lon: -79.95, positionAt: NOW + 5000 })], NOW + 5000);
  const { rows } = pack(glide, () => 0, never);
  expect(rows[0]).toBe(-79.95);
  expect(rows[6]).toBeCloseTo(-0.05);
});

test('estimates and aircraft on the ground are fainter, and hidden ones are left out', () => {
  const glide = new Glide();
  glide.update(
    [
      plane({ estimatedSince: NOW - 60_000 }),
      plane({ hex: 'a00002', onGround: true, altitude: null }),
      plane({ hex: 'a00003' }),
    ],
    NOW
  );
  const { rows, count } = pack(
    glide,
    () => 0,
    (a) => a.hex === 'a00003'
  );
  expect(count).toBe(2);
  expect([rows[10], rows[COLUMNS + 10]]).toEqual([0.55, 0.6]);
  expect(rows[COLUMNS + 12]).toBe(-1);
});

test('the color of an altitude is the one the map itself would use', () => {
  const dark = { dark: true } as MapPalette;
  expect(colorAt(dark, -500)).toBe(0xff9f5a);
  expect(colorAt(dark, 0)).toBe(0xff9f5a);
  expect(colorAt(dark, 5000)).toBe(0xffd166);
  expect(colorAt(dark, 2500)).toBe(0xffb860);
  expect(colorAt(dark, 60_000)).toBe(0xd3a6ff);
});
