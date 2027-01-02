import type { Settings } from '@/data/settings';

export interface OptionsSheetProps {
  open: boolean;
  onClose: () => void;
  onGone: () => void;
}

export const MAPS: { value: Settings['mapTheme']; label: string }[] = [
  { value: 'dark', label: 'Dark' },
  { value: 'light', label: 'Light' },
  { value: 'system', label: 'Automatic' },
];

export const UNITS: { value: Settings['units']; label: string; example: string }[] = [
  { value: 'aviation', label: 'Aviation', example: 'ft · kt · nm' },
  { value: 'metric', label: 'Metric', example: 'm · km/h · km' },
  { value: 'imperial', label: 'Imperial', example: 'ft · mph · mi' },
];

/** What the switch for them says. */
export const CORRIDORS = 'Where airliners usually fly';

export const hostOf = (url: string) => url.replace(/^https?:\/\//, '');
