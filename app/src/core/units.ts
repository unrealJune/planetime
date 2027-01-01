/** Figures as people read them. Aviation units are the default, as on any radar. */
export type Units = 'aviation' | 'metric' | 'imperial';

const group = (n: number) => Math.round(n).toLocaleString('en-US');

export function altitude(ft: number | null, onGround: boolean, units: Units): string {
  if (onGround) return 'Ground';
  if (ft == null) return '–';
  return units === 'metric' ? `${group(Math.round((ft * 0.3048) / 5) * 5)} m` : `${group(ft)} ft`;
}

export function speed(kt: number | null, units: Units): string {
  if (kt == null) return '–';
  if (units === 'metric') return `${group(kt * 1.852)} km/h`;
  if (units === 'imperial') return `${group(kt * 1.15078)} mph`;
  return `${group(kt)} kt`;
}

export function distance(nm: number, units: Units): string {
  const [value, unit] =
    units === 'metric'
      ? [nm * 1.852, 'km']
      : units === 'imperial'
        ? [nm * 1.15078, 'mi']
        : [nm, 'nm'];
  return `${value < 10 ? value.toFixed(1) : group(value)} ${unit}`;
}

export function track(degrees: number | null): string {
  if (degrees == null) return '–';
  return `${String(Math.round(degrees) % 360).padStart(3, '0')}°`;
}

export function verticalRate(fpm: number | null, units: Units): string {
  if (fpm == null) return '–';
  if (Math.abs(fpm) < 100) return 'Level';
  const sign = fpm > 0 ? '+' : '−';
  return units === 'metric'
    ? `${sign}${(Math.abs(fpm) * 0.00508).toFixed(1)} m/s`
    : `${sign}${group(Math.round(Math.abs(fpm) / 50) * 50)} ft/min`;
}

/** "1 hr 12 min", "9 min". */
export function duration(ms: number): string {
  const min = Math.max(0, Math.round(ms / 60_000));
  const hr = Math.floor(min / 60);
  return hr ? `${hr} hr${min % 60 ? ` ${min % 60} min` : ''}` : `${min} min`;
}

export function clock(at: number): string {
  return new Date(at).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
}
