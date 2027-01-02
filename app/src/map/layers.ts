import type {
  LineLayerSpecification,
  SymbolLayerSpecification,
} from '@maplibre/maplibre-gl-style-spec';

import { altitudeColor, type MapPalette } from './palette';

/** In drawing order: the first is under all the others. */
export const SOURCES = ['unseen', 'ahead', 'flown', 'tip', 'traffic', 'chosen'] as const;
export type SkySource = (typeof SOURCES)[number];

export type SkyLayer = (
  Omit<LineLayerSpecification, 'source'> | Omit<SymbolLayerSpecification, 'source'>
) & { source: SkySource };

interface Look {
  palette: MapPalette;
  /** What the pill over the selected aircraft says. */
  label: string | null;
  callsigns: boolean;
  altitudeColors: boolean;
  /** The phones draw the aircraft in a layer of their own: modules/planetime-planes. */
  planesElsewhere?: boolean;
}

/** How large an aircraft is at which zoom, and how far its halo reaches. */
export const PLANE_SIZES: [zoom: number, size: number][] = [
  [3, 0.32],
  [5, 0.46],
  [7, 0.7],
  [9, 0.9],
  [13, 1.25],
];
export const PLANE_HALO = 1.25;
/** From here on there is room for call signs. */
export const NAMES_FROM = 8;

/** How everything that flies is drawn. The phones and the web page share it, so they can't drift apart. */
export function skyLayers(look: Look): SkyLayer[] {
  const { palette, label, callsigns, altitudeColors } = look;
  const byAltitude = altitudeColor(palette);
  const trail: LineLayerSpecification['paint'] = {
    'line-color': altitudeColors ? byAltitude : palette.accent,
    'line-width': ['interpolate', ['linear'], ['zoom'], 4, 2, 10, 3.5, 14, 5],
  };
  /** Nobody saw it fly there. The same line, so that the way is one from the airport to the aircraft, but faint. */
  const unseen: LineLayerSpecification['paint'] = { ...trail, 'line-opacity': 0.35 };
  const round = { 'line-cap': 'round', 'line-join': 'round' } as const;
  const placed = {
    'icon-image': ['get', 'icon'],
    'icon-rotate': ['get', 'track'],
    'icon-rotation-alignment': 'map',
    'icon-allow-overlap': true,
    'icon-ignore-placement': true,
  } satisfies SymbolLayerSpecification['layout'];

  const all: SkyLayer[] = [
    { id: 'unseen', source: 'unseen', type: 'line', layout: round, paint: unseen },
    {
      id: 'ahead',
      source: 'ahead',
      type: 'line',
      layout: { 'line-cap': 'butt' },
      paint: {
        'line-color': palette.accent,
        'line-opacity': 0.75,
        'line-width': ['interpolate', ['linear'], ['zoom'], 4, 1.75, 10, 3],
        'line-dasharray': [3.2, 2.6],
      },
    },
    {
      id: 'flown',
      source: 'flown',
      type: 'line',
      filter: ['!', ['has', 'strength']],
      layout: round,
      paint: trail,
    },
    {
      // Round ends would overlap, and show as dots where a line is faint.
      id: 'fading',
      source: 'flown',
      type: 'line',
      filter: ['has', 'strength'],
      layout: { 'line-cap': 'butt' },
      paint: { ...trail, 'line-opacity': ['get', 'strength'] },
    },
    {
      id: 'tip',
      source: 'tip',
      type: 'line',
      filter: ['!', ['has', 'guess']],
      layout: round,
      paint: trail,
    },
    {
      id: 'tip-guess',
      source: 'tip',
      type: 'line',
      filter: ['has', 'guess'],
      layout: round,
      paint: unseen,
    },
    {
      id: 'traffic',
      source: 'traffic',
      type: 'symbol',
      layout: {
        ...placed,
        'icon-size': ['interpolate', ['linear'], ['zoom'], ...PLANE_SIZES.flat()],
      },
      paint: {
        'icon-color': altitudeColors ? byAltitude : palette.plane,
        'icon-opacity': ['get', 'opacity'],
        'icon-halo-color': palette.halo,
        'icon-halo-width': PLANE_HALO,
      },
    },
    {
      id: 'traffic-names',
      source: 'traffic',
      type: 'symbol',
      minzoom: NAMES_FROM,
      layout: {
        visibility: callsigns ? 'visible' : 'none',
        'text-field': ['get', 'name'],
        'text-font': ['Inter Medium'],
        'text-size': 11,
        'text-anchor': 'top',
        'text-offset': [0, 1.5],
        // No symbol-sort-key: each key would be drawn on its own. The data comes with the highest aircraft first.
        'text-optional': true,
      },
      paint: {
        'text-color': palette.label,
        'text-halo-color': palette.halo,
        'text-halo-width': 1.25,
        'text-opacity': ['get', 'opacity'],
      },
    },
    {
      id: 'chosen',
      source: 'chosen',
      type: 'symbol',
      layout: {
        ...placed,
        'icon-size': ['interpolate', ['linear'], ['zoom'], 3, 0.7, 9, 0.95, 13, 1.15],
      },
      paint: {
        'icon-color': palette.accent,
        'icon-halo-color': palette.halo,
        'icon-halo-width': 1.5,
      },
    },
    {
      id: 'chosen-name',
      source: 'chosen',
      type: 'symbol',
      layout: {
        'icon-image': palette.pill,
        'icon-text-fit': 'both',
        'icon-allow-overlap': true,
        'icon-ignore-placement': true,
        'text-field': label ?? '',
        'text-font': ['Inter SemiBold'],
        'text-size': 13,
        'text-anchor': 'bottom',
        'text-offset': [0, -1.9],
        'text-allow-overlap': true,
        'text-ignore-placement': true,
      },
      paint: { 'text-color': palette.onAccent },
    },
  ];
  return look.planesElsewhere ? all.filter((layer) => layer.id !== 'traffic') : all;
}
