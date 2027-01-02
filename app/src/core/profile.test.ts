import type { Aircraft, Airport, Detail, TrailPoint } from './api';
import { profileOf, profileSvg } from './profile';

const T = 1_798_828_818_000;
const airport = (icao: string, lat: number, lon: number, elevation: number): Airport => ({
  icao,
  iata: null,
  name: icao,
  shortName: icao,
  city: null,
  country: 'US',
  lat,
  lon,
  elevation,
});
const A = airport('AAAA', 30, -90, 100);
/** 600 nautical miles further north. */
const B = airport('BBBB', 40, -90, 900);

function flight(over: Partial<Aircraft>, trail: TrailPoint[], more: Partial<Detail> = {}): Detail {
  return {
    aircraft: {
      hex: 'abcdef',
      callsign: 'TST1',
      registration: null,
      typeCode: 'B738',
      shape: 'jet',
      lat: 35,
      lon: -90,
      track: 0,
      altitude: 36_000,
      onGround: false,
      speed: 450,
      verticalRate: 0,
      positionAt: T,
      emergency: null,
      military: false,
      ...over,
    },
    flight: {
      number: 'TST1',
      callsign: 'TST1',
      airline: null,
      origin: A,
      destination: B,
      routeConfidence: 'likely',
    },
    airframe: null,
    trail,
    progress: null,
    plan: null,
    ...more,
  } as Detail;
}
const plan = (filedAltitude: number) => ({ filedAltitude }) as Detail['plan'];
const climb: TrailPoint[] = [
  [-90, 30, null, T - 4_000_000],
  [-90, 31, 15_000, T - 3_600_000],
  [-90, 32, 36_000, T - 3_200_000],
  [-90, 33, 36_000, T - 2_800_000],
];

describe('the climb and descent of a flight', () => {
  test('what was seen ends where it is now, and the rest is level until it has to come down', () => {
    const p = profileOf(flight({}, climb))!;
    expect(p.seen).toHaveLength(1);
    expect(p.seen[0]![0]).toEqual([0, 100]);
    expect(p.seen[0]!.at(-1)).toEqual(p.now);
    expect(p.now[0]).toBeCloseTo(300, 0);
    expect(p.length).toBeCloseTo(600, 0);
    const [ahead] = p.expected;
    expect(ahead!.map(([, ft]) => Math.round(ft))).toEqual([36_000, 36_000, 900]);
    // Three degrees from 36,000 ft to a field at 900 ft.
    expect(p.downIn).toBeCloseTo(300 - 35_100 / 318, 0);
  });

  test('while it climbs, it goes on up to what it has filed', () => {
    const p = profileOf(
      flight({ lat: 31, altitude: 15_000, verticalRate: 2000 }, climb.slice(0, 2), {
        plan: plan(34_000),
      })
    )!;
    expect(p.expected[0]!.map(([, ft]) => Math.round(ft))).toEqual([15_000, 34_000, 34_000, 900]);
    expect(p.top).toBe(34_000);
    expect(p.filed).toBe(34_000);
  });

  test('a short flight has no level part, and never gets to where it is higher than it can come down from', () => {
    const near = { ...B, lat: 31.5 };
    const d = flight({ lat: 30.3, altitude: 6000, verticalRate: 2500 }, climb.slice(0, 1));
    const p = profileOf({ ...d, flight: { ...d.flight!, destination: near } })!;
    const [ahead] = p.expected;
    expect(ahead).toHaveLength(3);
    expect(ahead![1]![1]).toBeLessThan(36_000);
    expect(ahead![1]![1]).toBeCloseTo(900 + (ahead![2]![0] - ahead![1]![0]) * 318, 0);
  });

  test('on its way down it just comes down', () => {
    const p = profileOf(flight({ lat: 39.5, altitude: 11_000, verticalRate: -1800 }, climb))!;
    expect(p.expected.at(-1)).toHaveLength(2);
    expect(p.downIn).toBeNull();
  });

  test('what nobody saw at the beginning is expected, not seen', () => {
    const p = profileOf(flight({}, climb.slice(2)))!;
    expect(p.expected).toHaveLength(2);
    expect(p.expected[0]![0]).toEqual([0, 100]);
    expect(p.expected[0]!.at(-1)![1]).toBe(36_000);
    expect(p.seen[0]![0]![0]).toBeCloseTo(p.expected[0]!.at(-1)![0], 6);
  });

  test('a silence over an ocean is bridged, and the two sides stay in their places', () => {
    const later: TrailPoint[] = [...climb.slice(0, 3), [-90, 34.5, 38_000, T - 600_000]];
    const p = profileOf(flight({ altitude: 38_000 }, later))!;
    expect(p.seen).toHaveLength(2);
    expect(p.expected[0]!.map(([, ft]) => ft)).toEqual([36_000, 38_000]);
    expect(p.expected[0]![0]![0]).toBeCloseTo(p.seen[0]!.at(-1)![0], 6);
    expect(p.expected[0]![1]![0]).toBeCloseTo(p.seen[1]![0]![0], 6);
  });

  test('without a route there is only what was seen', () => {
    const p = profileOf(flight({}, climb, { flight: null }))!;
    expect(p.expected).toHaveLength(0);
    expect(p.length).toBeCloseTo(p.now[0], 6);
  });

  test('nothing to show on the ground, without an altitude, and after a few miles', () => {
    expect(profileOf(null)).toBeNull();
    expect(profileOf(flight({ onGround: true, altitude: null }, climb))).toBeNull();
    expect(profileOf(flight({ altitude: null }, climb))).toBeNull();
    expect(
      profileOf(flight({ lat: 30.1, altitude: 3000 }, climb.slice(0, 1), { flight: null }))
    ).toBeNull();
  });

  test('the picture stays inside its frame, also when it is higher than filed', () => {
    const p = profileOf(flight({ altitude: 41_000 }, climb, { plan: plan(30_000) }))!;
    const svg = profileSvg(
      p,
      { width: 300, height: 90 },
      {
        ramp: [[0, '#FF0000']],
        expected: '#888888',
        ground: '#444444',
        behind: '#FFFFFF',
      }
    );
    expect(svg).not.toMatch(/NaN|Infinity|undefined/);
    const points = [...svg.matchAll(/[ML](-?[\d.]+) (-?[\d.]+)/g)].map((m) => [+m[1]!, +m[2]!]);
    expect(points.length).toBeGreaterThan(8);
    for (const [x, y] of points) {
      expect(x).toBeGreaterThanOrEqual(0);
      expect(x).toBeLessThanOrEqual(300);
      expect(y).toBeGreaterThanOrEqual(0);
      expect(y).toBeLessThanOrEqual(90);
    }
  });
});
