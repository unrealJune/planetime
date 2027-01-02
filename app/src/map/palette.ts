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
  /** Where airliners usually fly: there to be seen, and behind everything that flies now. */
  corridor: string;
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
  corridor: '#6C9CC8',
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
  corridor: '#4F7EA8',
  pill: 'pill-light',
};

export function useMapPalette(): MapPalette {
  const { mapTheme } = useSettings();
  const system = useColorScheme();
  const theme = mapTheme === 'system' ? system : mapTheme;
  return theme === 'light' ? LIGHT : DARK;
}

const ALTITUDES = [0, 5000, 12_000, 22_000, 32_000, 42_000];

/** Low is warm, high is cool: one ramp per map, each readable on its land and water. */
const ramp = ({ dark }: Pick<MapPalette, 'dark'>) =>
  dark
    ? ['#FF9F5A', '#FFD166', '#9BE564', '#4FD8EB', '#8FB4FF', '#D3A6FF']
    : ['#B34700', '#8A6100', '#2F7300', '#006B7D', '#2A55C4', '#7A35B8'];

export function altitudeColor(palette: MapPalette): ExpressionSpecification {
  const colors = ramp(palette);
  return [
    'interpolate',
    ['linear'],
    ['get', 'alt'],
    ...ALTITUDES.flatMap((altitude, i) => [altitude, colors[i]!]),
  ] as ExpressionSpecification;
}

/** The same ramp as it is, for a picture beside the map. */
export const altitudeRamp = (dark: boolean): [ft: number, color: string][] =>
  ramp({ dark }).map((color, i) => [ALTITUDES[i]!, color]);

/** The same ramp for one altitude, as 0xRRGGBB. */
export function colorAt(palette: MapPalette, altitude: number): number {
  const colors = ramp(palette).map(colorNumber);
  const above = ALTITUDES.findIndex((each) => each > altitude);
  if (above <= 0) return above < 0 ? colors.at(-1)! : colors[0]!;
  const [from, to] = [ALTITUDES[above - 1]!, ALTITUDES[above]!];
  const t = (altitude - from) / (to - from);
  return [16, 8, 0].reduce((all, shift) => {
    const [a, b] = [(colors[above - 1]! >> shift) & 255, (colors[above]! >> shift) & 255];
    return all | (Math.round(a + (b - a) * t) << shift);
  }, 0);
}

export const colorNumber = (hex: string) => parseInt(hex.slice(1), 16);
