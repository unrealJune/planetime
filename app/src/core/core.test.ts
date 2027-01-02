import { type Board, boardSvg, PAINT, routeBoard, ROWS, textBoard } from './flipdot';
import type { Aircraft, Airport, TrailPoint } from './api';
import { emergencyOf, statusOf, timeOf } from './describe';
import { boundsOf, distanceNm, greatCircle, grow, isWithin, project, turn } from './geo';
import { COAST_MS, frameInterval, Glide } from './glide';
import { logsBody, scrub, traceparent, tracesBody } from './otlp';
import { pieces, wayAhead, wayBehind, waysOf } from './path';
import { altitude, duration, speed, track, verticalRate } from './units';

const MCO: [number, number] = [-81.309, 28.4294];
const CVG: [number, number] = [-84.6678, 39.0488];
const T = 1_798_828_818_000;

const dal2824: Aircraft = {
  hex: 'a44cfd',
  callsign: 'DAL2824',
  registration: 'N3764D',
  typeCode: 'B738',
  shape: 'jet',
  lat: 39.2234,
  lon: -84.6012,
  track: 231,
  altitude: 2725,
  onGround: false,
  speed: 169,
  verticalRate: -704,
  positionAt: T,
  emergency: null,
  military: false,
};

describe('geo', () => {
  test('MCO to CVG is about 658 nm', () => {
    expect(distanceNm(MCO, CVG)).toBeGreaterThan(655);
    expect(distanceNm(MCO, CVG)).toBeLessThan(662);
  });
  test('projecting lands where the distance says', () => {
    const to = project(CVG, 231, 10);
    expect(distanceNm(CVG, to)).toBeCloseTo(10, 6);
    expect(to[0]).toBeLessThan(CVG[0]);
    expect(to[1]).toBeLessThan(CVG[1]);
  });
  test('a Pacific route keeps going past 180 instead of wrapping', () => {
    const line = greatCircle([139.78, 35.55], [-122.38, 37.62]);
    for (let i = 1; i < line.length; i++)
      expect(Math.abs(line[i]![0] - line[i - 1]![0])).toBeLessThan(20);
    expect(line.at(-1)![0]).toBeCloseTo(360 - 122.38, 4);
  });
  test('turns go the short way', () => {
    expect(turn(350, 10)).toBe(20);
    expect(turn(10, 350)).toBe(-20);
  });
  test('growing a box over the antimeridian flips west and east', () => {
    const [w, , e] = grow([170, 0, 179, 10], 0.5);
    expect(w).toBeCloseTo(165.5);
    expect(e).toBeCloseTo(-176.5);
    expect(boundsOf([MCO, CVG])).toEqual([CVG[0], MCO[1], MCO[0], CVG[1]]);
  });

  it('knows whether a view is in one that was fetched', () => {
    expect(isWithin([1, 1, 2, 2], [0, 0, 3, 3])).toBe(true);
    expect(isWithin([-1, 1, 2, 2], [0, 0, 3, 3])).toBe(false);
    expect(isWithin([1, 1, 2, 4], [0, 0, 3, 3])).toBe(false);
    // The map counts on past the date line, and what was fetched starts again behind it.
    const pacific = grow([170, 0, 190, 20], 0.5);
    expect(isWithin([175, 1, 195, 19], pacific)).toBe(true);
    expect(isWithin([-175, 1, -165, 19], pacific)).toBe(true);
    expect(isWithin([530, 1, 540, 19], pacific)).toBe(true);
    expect(isWithin([-165, 1, -155, 19], pacific)).toBe(false);
    expect(isWithin([175, 1, 195, 19], [-180, -85, 180, 85])).toBe(true);
  });
});

describe('the way behind', () => {
  const airport = (lon: number, lat: number) => ({ icao: 'KJFK', lon, lat }) as Airport;
  const JFK = airport(-73.78, 40.64);
  const at = (lon: number, lat: number, minutes: number): TrailPoint => [
    lon,
    lat,
    37000,
    T + minutes * 60_000,
  ];

  test('first heard over Ireland, it came from New York without being seen', () => {
    const { seen, unseen } = wayBehind(JFK, [at(-12, 53, 0), at(-11.5, 53, 2)]);
    expect(seen).toHaveLength(1);
    expect(unseen).toHaveLength(1);
    expect(unseen[0]!.way[0]).toEqual([expect.closeTo(-73.78), expect.closeTo(40.64)]);
    expect(unseen[0]!.way.at(-1)).toEqual([expect.closeTo(-12), expect.closeTo(53)]);
  });
  test('an ocean between two points is not drawn as if it had been seen', () => {
    const { seen, unseen } = wayBehind(JFK, [
      at(-73.7, 40.7, 0),
      at(-73.2, 40.9, 2),
      at(-12, 53, 290),
      at(-11.5, 53, 292),
    ]);
    expect(seen.map((piece) => piece.length)).toEqual([2, 2]);
    expect(unseen).toHaveLength(1);
  });
  test('a flight seen from the start has no holes', () => {
    const trail = [
      at(-73.7, 40.7, 0),
      at(-73.6, 40.8, 2),
      at(-73.6, 40.8, 60),
      at(-73.5, 40.9, 62),
    ];
    expect(wayBehind(JFK, trail)).toEqual({ seen: [trail], unseen: [], open: false });
    expect(wayBehind(null, trail).unseen).toEqual([]);
    expect(wayBehind(JFK, [])).toEqual({ seen: [], unseen: [], open: false });
  });
  test('over the Pacific it goes the short way', () => {
    const { unseen } = wayBehind(airport(139.78, 35.55), [at(-140, 50, 0)]);
    expect(unseen[0]!.way.at(-1)![0]).toBeCloseTo(220);
  });
  const rounded = (way: number[][]) =>
    way.map((point) => point.map((x) => Math.round(x * 1e6) / 1e6));
  test('where flights usually go, it goes there, and meets the trail', () => {
    const usual: [number, number][] = [
      [-73.78, 40.64],
      [-50, 47],
      [-12.3, 53.1],
    ];
    const { unseen } = wayBehind(JFK, [at(-12, 53, 0), at(-11.5, 53, 2)], usual);
    expect(unseen).toHaveLength(1);
    expect(rounded(unseen[0]!.way)).toEqual([
      [-73.78, 40.64],
      [-50, 47],
      [-12, 53],
    ]);
    expect(wayBehind(JFK, [at(-12, 53, 0)], []).unseen[0]!.way.length).toBeGreaterThan(3);
  });
  test('ahead it goes as flights usually do, without what has been passed', () => {
    const usual: [number, number][] = [
      [170, 50],
      [175, 51],
      [-179, 52],
      [-170, 52],
    ];
    expect(rounded(wayAhead([170.2, 50], [-170, 52], usual))).toEqual([
      [170.2, 50],
      [175, 51],
      [181, 52],
      [190, 52],
    ]);
    expect(wayAhead([176, 51.2], [-170, 52], usual)).toHaveLength(3);
    // However far it is, the airport stays.
    expect(rounded(wayAhead([-160, 52], [-170, 52], usual)).at(-1)).toEqual([-170, 52]);
    expect(wayAhead([170, 50], [-170, 52]).length).toBeGreaterThan(2);
    expect(wayAhead([170, 50], [-170, 52], [])).toEqual(wayAhead([170, 50], [-170, 52]));
  });
  test('a way from nowhere fades in, and every other one is drawn in full', () => {
    const trail = [at(0, 50, 0), at(1, 50, 5), at(8, 50, 40)];
    expect(wayBehind(null, trail).open).toBe(true);
    expect(wayBehind(JFK, trail).open).toBe(false);
    const climbing: TrailPoint[] = [[0, 50, 3000, T], ...trail.slice(1)];
    expect(wayBehind(null, climbing).open).toBe(false);

    expect(pieces(trail, false).map((piece) => piece.strength)).toEqual([1, 1]);
    const drawn = pieces(trail, true);
    const strengths = drawn.map((piece) => piece.strength);
    expect(strengths).toEqual([...strengths].sort((a, b) => a - b));
    expect(strengths[0]).toBeLessThan(0.1);
    expect(strengths.at(-1)).toBe(1);
    // It is still the same line, without a hole.
    expect(drawn[0]!.from).toEqual(trail[0]);
    expect(drawn.at(-1)!.to).toEqual(trail[2]);
    drawn.slice(1).forEach((piece, i) => expect(piece.from).toEqual(drawn[i]!.to));
    expect(drawn.some((piece) => piece.to[0] === 1 && piece.to[1] === 50)).toBe(true);
  });
});

describe('ways that others have flown', () => {
  const [before, ahead, corridor]: [number, number][][] = [
    [
      [1, 50],
      [2, 50],
    ],
    [
      [3, 50],
      [4, 50],
    ],
    [
      [3, 51],
      [4, 51],
    ],
  ];

  it('takes earlier flights between the airports first, and then the corridors', () => {
    expect(waysOf({ usual: { flights: 2, before, ahead }, corridor })).toEqual({ before, ahead });
    expect(waysOf({ usual: { flights: 2, before, ahead: [] }, corridor })).toEqual({
      before,
      ahead: corridor,
    });
    expect(waysOf({ usual: null, corridor })).toEqual({ before: [], ahead: corridor });
  });

  it('knows nothing without either, and from an older server', () => {
    expect(waysOf({ usual: null, corridor: null })).toBeNull();
    expect(waysOf({})).toBeNull();
    expect(waysOf(null)).toBeNull();
  });
});

describe('glide', () => {
  test('flies on between fixes at its ground speed', () => {
    const g = new Glide();
    g.update([dal2824], T);
    const later = g.get('a44cfd', T + 10_000)!;
    expect(distanceNm([dal2824.lon, dal2824.lat], later.position)).toBeCloseTo(
      (169 * 10) / 3600,
      4
    );
  });
  test('a new fix never makes it jump, and it ends up where it really is', () => {
    const g = new Glide();
    g.update([dal2824], T);
    const at = T + 8000;
    const before = g.get('a44cfd', at)!;
    const fix = { ...dal2824, lat: 39.216, lon: -84.611, track: 226, speed: 167, positionAt: at };
    g.update([fix], at);
    const after = g.get('a44cfd', at)!;
    expect(distanceNm(before.position, after.position)).toBeLessThan(1e-6);
    expect(after.track).toBeCloseTo(before.track, 6);
    const truth = new Glide();
    truth.update([fix], at);
    expect(
      distanceNm(g.get('a44cfd', at + 2000)!.position, truth.get('a44cfd', at + 2000)!.position)
    ).toBeLessThan(1e-6);
  });
  test('ignores a fix older than the one it has', () => {
    const g = new Glide();
    g.update([dal2824], T);
    g.update([{ ...dal2824, lat: 40, positionAt: T - 5000 }], T + 1000);
    expect(g.get('a44cfd', T + 1000)!.aircraft.lat).toBe(39.2234);
  });
  test('stops guessing after a while, and fades', () => {
    const g = new Glide();
    g.update([dal2824], T);
    const a = g.get('a44cfd', T + COAST_MS)!;
    const b = g.get('a44cfd', T + COAST_MS + 60_000)!;
    expect(b.position).toEqual(a.position);
    expect(b.freshness).toBeLessThan(a.freshness);
  });
  test('keeps aircraft outside the area asked for, until they are old', () => {
    const g = new Glide();
    g.update([dal2824, { ...dal2824, hex: 'b' }], T);
    g.update([{ ...dal2824, positionAt: T + 8000 }], T + 8000);
    expect(g.size).toBe(2);
    g.update([{ ...dal2824, positionAt: T + 120_000 }], T + 120_000);
    expect(g.size).toBe(1);
  });
  test('a report beats any estimate, and an estimate no report but an old one', () => {
    const g = new Glide();
    const guess = { ...dal2824, lat: 41, positionAt: T, estimatedSince: T - 600_000 };
    g.update([guess], T);
    expect(g.get('a44cfd', T)!.freshness).toBeLessThan(0.7);
    // Older than the moment the estimate is for, and still news.
    const fix = { ...dal2824, positionAt: T - 3000 };
    g.update([fix], T);
    expect(g.get('a44cfd', T)!.aircraft).toBe(fix);
    expect(g.get('a44cfd', T)!.freshness).toBe(1);
    // From before that report, and then from it while flying on from it here is as good.
    g.update([{ ...guess, positionAt: T + 1000 }], T + 1000);
    const since = { ...dal2824, lat: 39.1, estimatedSince: T - 3000 };
    g.update([{ ...since, positionAt: T + 5000 }], T + 5000);
    expect(g.get('a44cfd', T + 5000)!.aircraft).toBe(fix);
    const later = T + COAST_MS;
    g.update([{ ...since, positionAt: later }], later);
    expect(g.get('a44cfd', later)!.aircraft.estimatedSince).toBe(T - 3000);
  });
  test('an estimate is flown to where the aircraft really is, also from far off', () => {
    const g = new Glide();
    g.update([{ ...dal2824, lat: 41, estimatedSince: T - 600_000 }], T);
    g.update([dal2824], T);
    expect(g.get('a44cfd', T)!.position[1]).toBeCloseTo(41, 6);
    expect(g.get('a44cfd', T + 1400)!.position[1]).toBeCloseTo(39.2234, 2);
  });
  test('what a complete answer leaves out has gone, unless it is elsewhere or newer than the question', () => {
    const g = new Glide();
    const there = (hex: string, lon: number) => ({ ...dal2824, hex, lon });
    g.update([there('a', -84), there('b', -84.2), there('far', -60)], T);
    g.update([there('new', -84.1)], T + 5000);
    const all = {
      within: [-90, 30, -80, 45] as [number, number, number, number],
      askedAt: T + 4000,
    };
    g.update([{ ...there('a', -84), positionAt: T + 6000 }], T + 6000, all);
    const seen = () => g.all(T + 6000).map((drawn) => drawn.aircraft.hex);
    expect(seen()).toEqual(['a', 'far', 'new']);
    // The one that is open keeps its last place, and comes back when it is heard again.
    expect(g.get('b', T + 6000)).not.toBeNull();
    g.update([{ ...there('b', -84.2), positionAt: T + 7000 }], T + 7000);
    expect(seen()).toContain('b');
  });
  test('redraws rarely zoomed out and often zoomed in', () => {
    expect(frameInterval(4, 39)).toBe(5000);
    expect(frameInterval(10, 39)).toBeLessThan(300);
    expect(frameInterval(15, 39)).toBe(66);
  });
  test('draws only what is in view, also over the date line', () => {
    const g = new Glide();
    g.update([dal2824, { ...dal2824, hex: 'b', lon: 179 }, { ...dal2824, hex: 'c', lon: -179 }], T);
    const seen = (within: [number, number, number, number]) =>
      g.all(T, within).map((drawn) => drawn.aircraft.hex);
    expect(seen([-90, 30, -80, 45])).toEqual(['a44cfd']);
    expect(seen([170, 30, -170, 45])).toEqual(['b', 'c']);
    expect(g.all(T)).toHaveLength(3);
  });
});

describe('words and figures', () => {
  test('matches the radar screen', () => {
    expect(altitude(2725, false, 'aviation')).toBe('2,725 ft');
    expect(altitude(2725, false, 'metric')).toBe('830 m');
    expect(altitude(0, true, 'aviation')).toBe('Ground');
    expect(speed(169, 'aviation')).toBe('169 kt');
    expect(track(231)).toBe('231°');
    expect(track(6.2)).toBe('006°');
    expect(track(359.7)).toBe('000°');
    expect(verticalRate(-704, 'aviation')).toBe('−700 ft/min');
    expect(duration(72 * 60_000)).toBe('1 hr 12 min');
  });
  test('an estimate says since when it is one', () => {
    expect(statusOf(dal2824, null, false, T)).toBe('Descending');
    const guess = { ...dal2824, estimatedSince: T - 7 * 60_000 };
    expect(statusOf(guess, null, false, T)).toBe('Estimated. Last heard from 7 min ago.');
    expect(statusOf(guess, null, true, T)).toMatch(/^Out of range/);
  });
  test('late, early and on time', () => {
    const stop = {
      scheduled: T,
      estimated: T + 18 * 60_000,
      actual: null,
    };
    expect(timeOf(stop)).toMatchObject({ note: '18 min late', late: true });
    expect(timeOf({ ...stop, actual: T - 6 * 60_000 })).toMatchObject({
      note: '6 min early',
      late: false,
    });
    expect(timeOf({ ...stop, estimated: T + 60_000 })).toMatchObject({ note: 'On time' });
    expect(timeOf({ ...stop, scheduled: null, estimated: null })).toBeNull();
  });
  test('"none" is not an emergency', () => {
    expect(emergencyOf({ ...dal2824, emergency: 'none' })).toBeNull();
    expect(emergencyOf({ ...dal2824, emergency: 'general' })).toBe('Emergency declared');
  });
});

describe('telemetry', () => {
  const span = {
    kind: 'span' as const,
    traceId: 'a'.repeat(32),
    spanId: 'b'.repeat(16),
    name: 'api.sky',
    request: true,
    start: T,
    end: T + 120.4,
    attributes: { 'http.route': '/api/v1/aircraft', count: 3, ratio: 0.5, late: false, none: null },
  };

  test('a span is OTLP: whole nanoseconds as text, and nothing for what is missing', () => {
    const body = JSON.parse(tracesBody({ 'service.name': 'planetime-app' }, [span]));
    const sent = body.resourceSpans[0].scopeSpans[0].spans[0];
    expect(sent).toMatchObject({
      kind: 3,
      startTimeUnixNano: `${T}000000`,
      endTimeUnixNano: `${T + 120}000000`,
      status: {},
    });
    expect(sent).not.toHaveProperty('parentSpanId');
    expect(sent.attributes).toEqual([
      { key: 'http.route', value: { stringValue: '/api/v1/aircraft' } },
      { key: 'count', value: { intValue: '3' } },
      { key: 'ratio', value: { doubleValue: 0.5 } },
      { key: 'late', value: { boolValue: false } },
    ]);
    expect(traceparent(span)).toBe(`00-${'a'.repeat(32)}-${'b'.repeat(16)}-01`);
  });

  test('a failed span and a log say how bad it was', () => {
    const traces = JSON.parse(tracesBody({}, [{ ...span, error: 'Timed out' }]));
    expect(traces.resourceSpans[0].scopeSpans[0].spans[0].status).toEqual({
      code: 2,
      message: 'Timed out',
    });
    const logs = JSON.parse(
      logsBody({}, [{ kind: 'log', at: T, severity: 'error', body: 'error', attributes: {} }])
    );
    expect(logs.resourceLogs[0].scopeLogs[0].logRecords[0]).toMatchObject({
      severityNumber: 17,
      severityText: 'ERROR',
      body: { stringValue: 'error' },
    });
  });

  test.each([
    'GET https://flights.example.com/api/v1/aircraft?bbox=-84.6678,39.0488,-81.3,28.4 failed',
    'Requesting: http://localhost:5241/map/tiles/8/68/97 failed (NSErrorFailingURLKey=http://localhost:5241/8/68/97)',
    'No answer from /api/v1/search?q=DAL2824',
    'center [-84.6678, 39.0488] is out of range',
    'Authorization: Bearer abc.DEF-123 was refused',
    'token eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJzb21lb25lIn0.c2ln is old',
  ])('nothing private survives in "%s"', (text) => {
    const said = scrub(text);
    for (const secret of ['84.66', '39.04', 'DAL2824', '/68/97', 'abc.DEF', 'eyJ', 'example.com'])
      expect(said).not.toContain(secret);
    expect(said.length).toBeGreaterThan(10);
  });
});

describe('flip-dot board', () => {
  const art = ({ cols, dots }: Board) =>
    Array.from({ length: ROWS }, (_, row) =>
      Array.from({ length: cols }, (_, col) => {
        const dot = dots.find((d) => d.col === col && d.row === row);
        return dot ? (dot.dim ? '-' : '#') : '.';
      }).join('')
    );

  it('keeps every dot on the board, wherever the aircraft is', () => {
    for (const fraction of [-1, 0, 0.5, 1, 2])
      for (const [from, to] of [
        ['MCO', 'CVG'],
        ['KMCO', 'KCVG'],
        ['---', 'CVG'],
      ] as const)
        for (const { col, row } of routeBoard(from, to, fraction).dots) {
          expect(col).toBeGreaterThanOrEqual(0);
          expect(col).toBeLessThan(63);
          expect(row).toBeLessThan(ROWS);
        }
  });

  it('draws the way flown solid and the rest dotted', () => {
    const middle = art(routeBoard('MCO', 'CVG', 0.5))[3]!;
    expect(middle.slice(19, 44)).toBe('########.#######..-.-.-.-');
  });

  it('is a picture with every lit dot in it once, in a few shapes', () => {
    const board = routeBoard('MCO', 'CVG', 0.5);
    const lit = boardSvg(board, PAINT.shore, 'lit');
    expect(lit.match(/M[\d.]+ [\d.]+h4v4h-4z/g)).toHaveLength(board.dots.length);
    expect(lit.match(/<path/g)!.length).toBeLessThanOrEqual(2 * PAINT.shore.ramp.length);
    expect(boardSvg(board, PAINT.shore, 'face').match(/h4v4h-4z/g)).toHaveLength(ROWS * board.cols);
  });

  it('writes letters', () => {
    expect(art(textBoard('T1'))).toEqual([
      '#####...#..',
      '..#....##..',
      '..#.....#..',
      '..#.....#..',
      '..#.....#..',
      '..#.....#..',
      '..#....###.',
    ]);
  });
});
