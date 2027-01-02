import type { Aircraft, Detail, Livery } from '@/core/api';
import { timeOf } from '@/core/describe';
import { distance, type Units, verticalRate } from '@/core/units';

export interface Row {
  label: string;
  value: string;
  /** Worth copying: an identifier, not a description. */
  copy?: boolean;
}

/** The facts about the aircraft, leaving out whatever isn't known. */
export function factsOf(a: Aircraft, d: Detail | null, units: Units): Row[] {
  const { flight, airframe, progress } = d ?? {};
  const type = [airframe?.kind, airframe?.typeCode ?? a.typeCode].filter(Boolean).join(' · ');
  const rows: (Row | null)[] = [
    a.onGround ? null : { label: 'Vertical speed', value: verticalRate(a.verticalRate, units) },
    progress ? { label: 'To go', value: distance(progress.remainingNm, units) } : null,
    flight?.airline ? { label: 'Operator', value: flight.airline.name } : null,
    type ? { label: 'Type', value: type } : null,
    a.callsign ? { label: 'Call sign', value: a.callsign, copy: true } : null,
    { label: 'ICAO address', value: a.hex.toUpperCase(), copy: true },
  ];
  return rows.filter((r) => r != null);
}

export interface Leg {
  title: string;
  time: string;
  note: string | null;
  late: boolean;
}

/** Departure and arrival from the filed plan. */
export function legsOf(d: Detail | null): Leg[] {
  if (!d?.plan) return [];
  return (
    [
      ['Departure', d.plan.departure],
      ['Arrival', d.plan.arrival],
    ] as const
  ).flatMap(([title, stop]) => {
    const time = timeOf(stop);
    return time ? [{ title, ...time }] : [];
  });
}

/** What a livery is called, and the credit that it is shown under. */
export const liveryWords = ({ name, special, credit }: Livery) => ({
  name: name ?? (special ? 'Special livery' : null),
  credit: `Aircraft image: ${credit}`,
});

/** What is more guess than fact about the route: where it goes, or else the dashed way there. */
export function routeNoteOf(d: Detail | null): string | null {
  if (d?.flight?.routeConfidence === 'unconfirmed')
    return 'This aircraft isn’t on the usual path for this route, so the route may be out of date.';
  if (!d?.flight?.destination || d.aircraft.onGround) return null;
  if (d.usual && d.usual.ahead.length > 1)
    return `On the map, the dashed line is how ${d.usual.flights} earlier flights went, not the filed route.`;
  return d.corridor && d.corridor.length > 1
    ? 'On the map, the dashed line follows the air corridors that other flights take, not the filed route.'
    : 'On the map, the dashed line is the shortest way there, not the filed route.';
}
