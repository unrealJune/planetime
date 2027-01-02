import type { Ref } from 'react';

import type { Airport, Corridors, TrailPoint } from '@/core/api';
import type { Bounds, Position } from '@/core/geo';
import type { Glide } from '@/core/glide';
import type { Ways } from '@/core/path';

export interface SkyMapRef {
  /** Brings one aircraft into the part of the map the sheet leaves free, and keeps it there. */
  follow(hex: string): void;
  /** The whole flight, end to end. */
  showRoute(points: Position[]): void;
  goTo(center: Position, zoom: number): void;
  /** Turns the map back to north up. */
  faceNorth(): void;
  /** One step in or out, for a mouse without a wheel. Only on the web. */
  zoomBy?(step: number): void;
}

export interface SkyMapProps {
  glide: Glide;
  selected: string | null;
  label: string | null;
  trail: TrailPoint[];
  ways: Ways | null;
  /** Null while they are switched off. */
  corridors: Corridors | null;
  origin: Airport | null;
  destination: Airport | null;
  /** Height the sheet covers, so "the middle" is the middle of what can be seen. */
  covered: number;
  userLocation: boolean;
  onSelect: (hex: string | null) => void;
  onBounds: (bounds: Bounds) => void;
  onFollowChange: (following: boolean) => void;
  ref?: Ref<SkyMapRef>;
}

/** Far enough out for a phone to show a flight from Tokyo to London. */
export const FURTHEST_OUT = 0.5;

/** Where the map opens the first time, before it has a place of its own to return to. */
export const FIRST_VIEW = { center: [-84.5, 39.1] as [number, number], zoom: 7.2 };
