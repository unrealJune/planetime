import type { Aircraft, Airport } from '@/core/api';

export interface SearchSheetProps {
  open: boolean;
  onAircraft: (aircraft: Aircraft) => void;
  onAirport: (airport: Airport) => void;
  onClose: () => void;
  onGone: () => void;
}

export const placeOf = (a: Airport) => [a.city, a.country].filter(Boolean).join(', ');
