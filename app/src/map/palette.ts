import type { ExpressionSpecification } from '@maplibre/maplibre-gl-style-spec';
import { useColorScheme } from 'react-native';

import { useSettings } from '@/data/settings';

/** Colors drawn over the map. They belong to the map style, not to the app's light or dark mode. */
export interface MapPalette {
  dark: boolean;
  land: string;
  plane: string;
  /** Around each aircraft, so it reads over labels and roads. */
  halo: string;
  accent: string;
  label: string;
  onAccent: string;
  pill: 'pill-dark' | 'pill-light';
}

const DARK: MapPalette = {
  dark: true,
  land: '#233549',
  plane: '#FFFFFF',
  halo: 'rgba(13, 24, 38, 0.75)',
  accent: '#61FFD5',
  label: '#E3ECF3',
  onAccent: '#06251D',
  pill: 'pill-dark',
};

const LIGHT: MapPalette = {
  dark: false,
  land: '#F1F3F1',
  plane: '#22313F',
  halo: 'rgba(255, 255, 255, 0.9)',
  accent: '#00705A',
  label: '#22313F',
  onAccent: '#FFFFFF',
  pill: 'pill-light',
};

export function useMapPalette(): MapPalette {
  const { mapTheme } = useSettings();
  const system = useColorScheme();
  const theme = mapTheme === 'system' ? system : mapTheme;
  return theme === 'light' ? LIGHT : DARK;
}

/** Low is warm, high is cool: one ramp per map, each readable on its land and water. */
export function altitudeColor({ dark }: MapPalette): ExpressionSpecification {
  const stops = dark
    ? ['#FF9F5A', '#FFD166', '#9BE564', '#4FD8EB', '#8FB4FF', '#D3A6FF']
    : ['#B34700', '#8A6100', '#2F7300', '#006B7D', '#2A55C4', '#7A35B8'];
  return [
    'interpolate',
    ['linear'],
    ['get', 'alt'],
    0,
    stops[0]!,
    5000,
    stops[1]!,
    12_000,
    stops[2]!,
    22_000,
    stops[3]!,
    32_000,
    stops[4]!,
    42_000,
    stops[5]!,
  ];
}
