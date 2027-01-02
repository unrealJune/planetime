import { useMemo } from 'react';

import type { Detail } from '@/core/api';
import { type ProfilePaint, profileOf, profileSvg } from '@/core/profile';
import { altitude, distance } from '@/core/units';
import { useSettings } from '@/data/settings';
import { altitudeRamp } from '@/map/palette';

/** Keeps a number and its unit on one line. */
const NO_BREAK = '\u00A0';
/** Less than this is not worth a number: it is about to start down. */
const SOON_NM = 5;

const PAINT = {
  dark: { expected: '#9FB0BC', ground: '#4A5A66', plain: '#61FFD5' },
  light: { expected: '#6B7C88', ground: '#C3CDD3', plain: '#00705A' },
};

/** The climb and descent of a flight as a picture, with what there is to say about it. Null when too little is known. */
export function useProfile(
  detail: Detail | null,
  size: { width: number; height: number },
  dark: boolean,
  behind: string
) {
  const { units, altitudeColors } = useSettings();
  const { width, height } = size;
  const profile = useMemo(() => profileOf(detail), [detail]);
  const picture = useMemo(() => {
    if (!profile) return null;
    const { plain, ...paint } = PAINT[dark ? 'dark' : 'light'];
    const ramp: ProfilePaint['ramp'] = altitudeColors ? altitudeRamp(dark) : [[0, plain]];
    const svg = profileSvg(profile, { width, height }, { ...paint, ramp, behind });
    return `data:image/svg+xml;base64,${btoa(svg)}`;
  }, [profile, width, height, dark, altitudeColors, behind]);
  if (!profile || !picture) return null;

  const { filed, top, downIn, expected } = profile;
  const highest = filed
    ? `Filed ${altitude(filed, false, units)}`
    : `Up to ${altitude(top, false, units)}`;
  const note =
    downIn != null
      ? downIn < SOON_NM
        ? 'Dashed is what to expect. It should start down about now.'
        : `Dashed is what to expect. It should start down in about ${distance(downIn, units).replace(' ', NO_BREAK)}.`
      : expected.length
        ? 'Dashed is what to expect.'
        : null;
  return {
    picture,
    title: 'Climb and descent',
    highest,
    note,
    label: `Altitude along the way. ${highest}.`,
  };
}
