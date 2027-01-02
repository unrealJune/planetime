import { useEffect, useEffectEvent } from 'react';

import type { Aircraft } from '@/core/api';
import { type Glide, GUESS_FRESHNESS } from '@/core/glide';
import { serverNow } from '@/data/sky';
import * as Planes from '../../modules/planetime-planes';

import { PLANE_HALO, PLANE_SIZES } from './layers';
import { colorAt, colorNumber, type MapPalette } from './palette';

const CELLS = new Map(Planes.SHAPES.map((shape, i) => [shape, i]));
const OTHER = CELLS.get('unknown')!;
/** The color of an altitude is worked out once for every so many feet. */
const STEP_FT = 250;

/** All aircraft as the layer wants them: a row of numbers for each, in the order of `Column` in planes.hpp. */
export function pack(
  glide: Glide,
  paint: (aircraft: Aircraft) => number,
  hidden: (aircraft: Aircraft) => boolean
): { rows: Float64Array; count: number } {
  const rows = new Float64Array(glide.size * Planes.COLUMNS);
  let count = 0;
  for (const { fix, fixedAt, dLon, dLat, dTrack } of glide.kept()) {
    if (hidden(fix)) continue;
    const moving = fix.track != null && fix.speed != null && fix.speed > 2;
    const strength = (fix.estimatedSince != null ? GUESS_FRESHNESS : 1) * (fix.onGround ? 0.6 : 1);
    rows.set(
      [
        fix.lon,
        fix.lat,
        fix.track ?? 0,
        moving ? fix.speed! : 0,
        fix.positionAt,
        fixedAt,
        dLon,
        dLat,
        dTrack,
        paint(fix),
        strength,
        CELLS.get(fix.outline ?? fix.shape) ?? CELLS.get(fix.shape) ?? OTHER,
        fix.altitude ?? (fix.onGround ? -1 : 0),
      ],
      count++ * Planes.COLUMNS
    );
  }
  return { rows, count };
}

/** To be called for every style the map has loaded: it takes the layers of the last one with it. */
export const attachPlanes = () => void Planes.attach('chosen');

const HALO = /rgba\((\d+), (\d+), (\d+), ([\d.]+)\)/;

interface Props {
  glide: Glide;
  palette: MapPalette;
  selected: string | null;
  ground: boolean;
  altitudeColors: boolean;
}

/**
 * Hands over the aircraft whenever there is news of them. In between, the layer flies them on by itself, as `Glide` does.
 * The selected one is missing: it is larger, and it has a name.
 */
export function usePlanes({ glide, palette, selected, ground, altitudeColors }: Props) {
  const send = useEffectEvent(() => {
    const colors = new Map<number, number>();
    const plain = colorNumber(palette.plane);
    const paint = ({ altitude }: Aircraft) => {
      if (!altitudeColors) return plain;
      const step = Math.round((altitude ?? 0) / STEP_FT);
      let color = colors.get(step);
      if (color == null) colors.set(step, (color = colorAt(palette, step * STEP_FT)));
      return color;
    };
    const { rows, count } = pack(
      glide,
      paint,
      (a) => a.hex === selected || (a.onGround && !ground)
    );
    Planes.set(rows, count, serverNow() - Date.now());
  });
  useEffect(() => {
    send();
    return glide.watch(send);
  }, [glide, palette.dark, selected, ground, altitudeColors]);

  const { halo } = palette;
  useEffect(() => {
    const [red, green, blue, alpha] = HALO.exec(halo)!.slice(1).map(Number) as number[];
    Planes.look(PLANE_SIZES.flat(), [red! / 255, green! / 255, blue! / 255, alpha!, PLANE_HALO]);
  }, [halo]);

  useEffect(() => () => void Planes.detach(), []);
}
