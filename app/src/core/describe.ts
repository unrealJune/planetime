import type { Aircraft, Detail, Stop } from './api';
import { clock, duration } from './units';

/** The largest line: a flight number if it has one, else whatever names it best. */
export function titleOf(a: Aircraft, d?: Detail | null): string {
  return d?.flight?.number ?? a.callsign ?? a.registration ?? a.hex.toUpperCase();
}

/** "Delta Air Lines · 737-800", from whatever is known. */
export function subtitleOf(a: Aircraft, d?: Detail | null): string {
  const who = d?.flight?.airline?.name ?? (a.military ? 'Military' : null);
  const what = d?.airframe?.model ?? d?.airframe?.name ?? a.typeCode;
  return [who, what].filter(Boolean).join(' · ') || 'Unidentified aircraft';
}

/** What it is doing now, in a word or two. */
export function phaseOf(a: Aircraft, d?: Detail | null): string {
  if (a.onGround) return 'On the ground';
  const rate = a.verticalRate ?? 0;
  const left = d?.progress?.remainingNm;
  if (left != null && left < 30 && (a.altitude ?? 99_999) < 6000 && rate < 300) return 'Landing';
  if (rate > 300) return 'Climbing';
  if (rate < -300) return 'Descending';
  return 'Cruising';
}

/** "Lands in 9 min", or null when there is nothing to base it on. */
export function arrivalOf(d: Detail | null | undefined, now: number): string | null {
  const at = d?.plan?.arrival.estimated ?? d?.progress?.etaMs;
  if (at == null || d?.aircraft.onGround) return null;
  return at - now < 60_000 ? 'Landing now' : `Lands in ${duration(at - now)}`;
}

/** What it is doing, in a line, and how well that is known. */
export function statusOf(a: Aircraft, d: Detail | null, lost: boolean, now: number): string {
  if (lost) return 'Out of range. This is where it was last seen.';
  if (a.estimatedSince != null)
    return `Estimated. Last heard from ${duration(Math.max(60_000, now - a.estimatedSince))} ago.`;
  return [phaseOf(a, d), arrivalOf(d, now)].filter(Boolean).join(' · ');
}

/** The time that matters for a stop, and how far it is from the schedule. */
export function timeOf(stop: Stop): { time: string; note: string | null; late: boolean } | null {
  const at = stop.actual ?? stop.estimated ?? stop.scheduled;
  if (at == null) return null;
  const off = stop.scheduled == null ? 0 : at - stop.scheduled;
  const late = off >= 5 * 60_000;
  const early = off <= -5 * 60_000;
  return {
    time: clock(at),
    note: late
      ? `${duration(off)} late`
      : early
        ? `${duration(-off)} early`
        : stop.scheduled
          ? 'On time'
          : null,
    late,
  };
}

/** The squawks that mean trouble, said plainly. */
export function emergencyOf(a: Aircraft): string | null {
  switch (a.emergency) {
    case null:
    case 'none':
      return null;
    case 'nordo':
      return 'Lost radio contact';
    case 'unlawful':
      return 'Hijack code set';
    case 'lifeguard':
      return 'Medical flight';
    case 'minfuel':
      return 'Low on fuel';
    default:
      return 'Emergency declared';
  }
}
