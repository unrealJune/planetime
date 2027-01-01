import { useEffect, useEffectEvent, useMemo, useState } from 'react';
import { AppState } from 'react-native';

import type { Airport, TrailPoint } from '@/core/api';
import { greatCircle, type Position, wrapLon } from '@/core/geo';
import { type Drawn, frameInterval, type Glide } from '@/core/glide';
import { serverNow } from '@/data/sky';

import type { SkySource } from './layers';

export interface TrafficProps {
  glide: Glide;
  zoom: number;
  lat: number;
  selected: string | null;
  trail: TrailPoint[];
  destination: Airport | null;
  ground: boolean;
  altitudeColors: boolean;
}

const EMPTY: GeoJSON.FeatureCollection = { type: 'FeatureCollection', features: [] };

const collection = (features: GeoJSON.Feature[]): GeoJSON.FeatureCollection => ({
  type: 'FeatureCollection',
  features,
});

const line = (coordinates: Position[], properties: object = {}): GeoJSON.Feature => ({
  type: 'Feature',
  properties,
  geometry: { type: 'LineString', coordinates },
});

function plane({ aircraft: a, position, track, freshness }: Drawn): GeoJSON.Feature {
  return {
    type: 'Feature',
    id: a.hex,
    properties: {
      hex: a.hex,
      icon: `plane-${a.shape}`,
      name: a.callsign ?? a.registration ?? '',
      track,
      alt: a.altitude ?? 0,
      opacity: a.onGround ? freshness * 0.6 : freshness,
      // Collisions between labels: the higher aircraft keeps its name.
      order: -(a.altitude ?? 0),
    },
    geometry: { type: 'Point', coordinates: position },
  };
}

/** Longitudes that run on past ±180, so a trail over the date line is not drawn round the world. */
function unwrap(points: Position[]): Position[] {
  let last = points[0]?.[0] ?? 0;
  return points.map(([lon, lat]) => {
    last += wrapLon(lon - last);
    return [last, lat];
  });
}

interface Frame {
  traffic: GeoJSON.FeatureCollection;
  chosen: GeoJSON.FeatureCollection;
  /** From the last recorded point to the aircraft as drawn, so the trail never lags or leads it. */
  tip: GeoJSON.FeatureCollection;
  ahead: GeoJSON.FeatureCollection;
}

const BLANK: Frame = { traffic: EMPTY, chosen: EMPTY, tip: EMPTY, ahead: EMPTY };

/**
 * Everything that flies. It redraws on its own clock, apart from the rest of the screen, at the
 * slowest rate that still looks continuous at this zoom.
 */
export function useTraffic(props: TrafficProps): Record<SkySource, GeoJSON.FeatureCollection> {
  const { glide, zoom, lat, selected, trail, altitudeColors } = props;
  const [frame, setFrame] = useState<Frame>(BLANK);

  const draw = useEffectEvent(() => {
    const now = serverNow();
    const others: GeoJSON.Feature[] = [];
    for (const drawn of glide.all(now)) {
      if (drawn.aircraft.hex === selected) continue;
      if (drawn.aircraft.onGround && !props.ground) continue;
      others.push(plane(drawn));
    }
    const me = selected ? glide.get(selected, now) : null;
    if (!me) {
      setFrame({ ...BLANK, traffic: collection(others) });
      return;
    }
    const last = trail.at(-1);
    const to = props.destination;
    const flying = !me.aircraft.onGround && to != null;
    setFrame({
      traffic: collection(others),
      chosen: collection([plane(me)]),
      tip: last
        ? collection([
            line(unwrap([[last[0], last[1]], me.position]), { alt: me.aircraft.altitude ?? 0 }),
          ])
        : EMPTY,
      ahead: flying ? collection([line(greatCircle(me.position, [to.lon, to.lat]))]) : EMPTY,
    });
  });

  const every = frameInterval(zoom, lat);
  useEffect(() => {
    let timer: ReturnType<typeof setInterval> | undefined;
    const start = () => {
      clearInterval(timer);
      draw();
      timer = setInterval(draw, every);
    };
    start();
    const sub = AppState.addEventListener('change', (s) =>
      s === 'active' ? start() : clearInterval(timer)
    );
    return () => {
      clearInterval(timer);
      sub.remove();
    };
  }, [every, selected, trail, props.destination, props.ground]);

  const flown = useMemo(() => {
    const points = unwrap(trail.map(([lon, lat]) => [lon, lat]));
    if (points.length < 2) return EMPTY;
    if (!altitudeColors) return collection([line(points)]);
    return collection(
      points.slice(1).map((p, i) => line([points[i]!, p], { alt: trail[i + 1]![2] ?? 0 }))
    );
  }, [trail, altitudeColors]);

  return { ...frame, flown };
}
