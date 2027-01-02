import { useMemo } from 'react';

import type { Airport, Detail } from '@/core/api';
import { routeBoard } from '@/core/flipdot';

const codeOf = (airport: Airport | null) => (airport ? (airport.iata ?? airport.icao) : '---');

/** The flight as a departure board would show it, and what that says to somebody who can't see it. */
export function useBoard(detail: Detail | null) {
  const origin = detail?.flight?.origin ?? null;
  const destination = detail?.flight?.destination ?? null;
  const from = codeOf(origin);
  const to = codeOf(destination);
  // In steps the board can show, so that it isn't drawn again for nothing.
  const fraction = Math.round((detail?.progress?.fraction ?? 0.5) * 50) / 50;
  const board = useMemo(() => routeBoard(from, to, fraction), [from, to, fraction]);
  const label = `${origin?.name ?? 'Unknown origin'} to ${destination?.name ?? 'unknown destination'}`;
  return { board, label, origin, destination };
}
