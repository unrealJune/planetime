import { useEffect, useEffectEvent, useMemo, useRef, useState } from 'react';
import { AppState } from 'react-native';

import type { Airport, Corridors, TrailPoint } from '@/core/api';
import { distanceNm, greatCircle, grow, type Position, unwrap } from '@/core/geo';
import { BLEND_MS, type Drawn, frameInterval, type Glide } from '@/core/glide';
import type { Look } from '@/core/look';
import { pieces, wayAhead, wayBehind, type Ways } from '@/core/path';
import { serverNow } from '@/data/sky';

import { NAMES_FROM, type SkySource } from './layers';

export interface TrafficProps {
  glide: Glide;
  look: Look;
  selected: string | null;
  trail: TrailPoint[];
  ways: Ways | null;
  corridors: Corridors | null;
  origin: Airport | null;
  destination: Airport | null;
  ground: boolean;
  altitudeColors: boolean;
  callsigns: boolean;
  /** Something else draws the aircraft, and only call signs are needed from here. */
  planesElsewhere?: boolean;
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

/** To a meter. All of it is written out as text on its way to the map, and short numbers are quicker. */
const tidy = (degrees: number) => Math.round(degrees * 1e5) / 1e5;

function plane({ aircraft: a, position, track, freshness }: Drawn): GeoJSON.Feature {
  return {
    type: 'Feature',
    id: a.hex,
    properties: {
      hex: a.hex,
      icon: `plane-${a.outline ?? a.shape}`,
      name: a.callsign ?? a.registration ?? '',
      track,
      alt: a.altitude ?? 0,
      opacity: a.onGround ? freshness * 0.6 : freshness,
    },
    geometry: { type: 'Point', coordinates: [tidy(position[0]), tidy(position[1])] },
  };
}

interface Frame {
  traffic: GeoJSON.FeatureCollection;
  chosen: GeoJSON.FeatureCollection;
  /** From the last recorded point to the aircraft as drawn, so the trail never lags or leads it. A guess when that is one. */
  tip: GeoJSON.FeatureCollection;
  ahead: GeoJSON.FeatureCollection;
}

const BLANK: Frame = { traffic: EMPTY, chosen: EMPTY, tip: EMPTY, ahead: EMPTY };

/** Planes this far outside the view, as a part of it, are drawn as well, so that a pan doesn't run into nothing. */
const MARGIN = 0.5;
const SOONEST_MS = 66;
/** With nothing to draw, only to notice when that changes. */
const IDLE_MS = 2000;
/** While the map is being moved it needs the time for itself, and nobody sees an aircraft creep. */
const HELD_MS = [250, 600] as const;

/**
 * Everything that flies. It redraws on its own clock, apart from the rest of the screen, at the
 * slowest rate that still looks continuous at this zoom, and when there is something new.
 */
export function useTraffic(props: TrafficProps): Record<SkySource, GeoJSON.FeatureCollection> {
  const { glide, look, selected, trail, altitudeColors } = props;
  const [frame, setFrame] = useState<Frame>(BLANK);
  const ahead = useRef<{
    from: Position;
    to: Airport;
    ways: Ways | null;
    line: GeoJSON.FeatureCollection;
  }>(null);

  /** The way ahead hardly changes, and its old end is hidden under the trail. So it is made anew only now and then. */
  const wayTo = (to: Airport, ways: Ways | null, from: Position) => {
    const old = ahead.current;
    // Eight points on the screen.
    const far = (8 * 42 * Math.cos((look.lat * Math.PI) / 180)) / 2 ** look.zoom;
    if (old?.to.icao === to.icao && old.ways === ways && distanceNm(old.from, from) < far)
      return old.line;
    const line_ = collection([line(wayAhead(from, [to.lon, to.lat], ways?.ahead))]);
    ahead.current = { from, to, ways, line: line_ };
    return line_;
  };

  const draw = useEffectEvent(() => {
    const now = serverNow();
    const names = props.callsigns && look.zoom >= NAMES_FROM - 0.5;
    const others: Drawn[] = [];
    if (names || !props.planesElsewhere) {
      for (const drawn of glide.all(now, look.bounds && grow(look.bounds, MARGIN))) {
        if (drawn.aircraft.hex === selected) continue;
        if (drawn.aircraft.onGround && !props.ground) continue;
        others.push(drawn);
      }
      // Where names are too close to each other, the first one stays: that of the higher aircraft.
      if (names) others.sort((a, b) => (b.aircraft.altitude ?? 0) - (a.aircraft.altitude ?? 0));
    }
    const traffic = others.length ? collection(others.map(plane)) : EMPTY;
    const me = selected ? glide.get(selected, now) : null;
    if (!me) {
      setFrame(traffic === EMPTY ? BLANK : { ...BLANK, traffic });
      return;
    }
    const last = trail.at(-1);
    const to = props.destination;
    const flying = !me.aircraft.onGround && to != null;
    setFrame({
      traffic,
      chosen: collection([plane(me)]),
      tip: last
        ? collection([
            me.aircraft.estimatedSince == null
              ? line(unwrap([[last[0], last[1]], me.position]), { alt: me.aircraft.altitude ?? 0 })
              : line(greatCircle([last[0], last[1]], me.position), {
                  guess: true,
                  alt: me.aircraft.altitude ?? 0,
                }),
          ])
        : EMPTY,
      ahead: flying ? wayTo(to, props.ways, me.position) : EMPTY,
    });
  });

  const idle = useEffectEvent(
    () =>
      !!props.planesElsewhere && !selected && !(props.callsigns && look.zoom >= NAMES_FROM - 0.5)
  );

  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | undefined;
    let drawnAt = 0;
    let due = 0;
    let newsAt = 0;
    const plan = (wait: number) => {
      clearTimeout(timer);
      due = Date.now() + wait;
      timer = setTimeout(go, wait);
    };
    const go = () => {
      draw();
      drawnAt = Date.now();
      if (idle()) return plan(IDLE_MS);
      const every = frameInterval(look.zoom, look.lat);
      // A correction is flown in a second or so, and zoomed out the next redraw would be long after it.
      const corrected = newsAt + BLEND_MS - drawnAt;
      if (look.held) plan(Math.max(HELD_MS[0], Math.min(HELD_MS[1], every)));
      else plan(corrected > 0 ? Math.min(every, Math.max(SOONEST_MS, corrected)) : every);
    };
    /** There is something new to see. */
    const soon = () => {
      const wait = Math.max(0, drawnAt + SOONEST_MS - Date.now());
      if (!look.held && Date.now() + wait < due) plan(wait);
    };
    go();
    const news = () => {
      newsAt = Date.now();
      soon();
    };
    const unwatch = [glide.watch(news), look.watch(soon)];
    const sub = AppState.addEventListener('change', (s) =>
      s === 'active' ? go() : clearTimeout(timer)
    );
    return () => {
      clearTimeout(timer);
      unwatch.forEach((stop) => stop());
      sub.remove();
    };
  }, [glide, look, selected, trail, props.ways, props.destination, props.ground, props.callsigns]);

  const behind = useMemo(() => {
    const { seen, unseen, open } = wayBehind(props.origin, trail, props.ways?.before);
    const flown = seen.flatMap((part, i) => {
      const fades = open && i === 0;
      const points = unwrap(part.map(([lon, lat]) => [lon, lat]));
      if (points.length < 2) return [];
      if (!altitudeColors && !fades) return [line(points)];
      const placed = part.map((p, j): TrailPoint => [points[j]![0], points[j]![1], p[2], p[3]]);
      return pieces(placed, fades).map(({ from, to, strength }) =>
        line(
          [
            [from[0], from[1]],
            [to[0], to[1]],
          ],
          strength < 1 ? { alt: to[2] ?? 0, strength } : { alt: to[2] ?? 0 }
        )
      );
    });
    return {
      flown: collection(flown),
      unseen: collection(unseen.map(({ way, altitude }) => line(way, { alt: altitude ?? 0 }))),
    };
  }, [trail, props.ways, props.origin, altitudeColors]);

  return { ...frame, ...behind, corridors: props.corridors ?? EMPTY };
}
