import {
  type LngLatBoundsLike,
  Map as MapLibreMap,
  type MapMouseEvent,
  Marker,
  setWorkerUrl,
} from 'maplibre-gl';
import { useEffect, useEffectEvent, useImperativeHandle, useRef, useState } from 'react';

import { type Camera, movedAway } from '@/core/follow';
import { type Bounds, boundsOf, greatCircle, type Position, unwrap } from '@/core/geo';
import { Look } from '@/core/look';
import { useClient } from '@/data/session';
import { useSettings } from '@/data/settings';
import { serverNow } from '@/data/sky';
import { lastView } from '@/data/view';
import { ISLAND, isWide } from '@/web/layout';
import { Sky } from '@/web/Sky';

import { setBearing } from './bearing';
import { FIRST_VIEW, FURTHEST_OUT, type SkyMapProps } from './mapProps';
import { useMapPalette } from './palette';
import { mapProblem } from './problems';

// MapLibre looks for its worker next to its own file, and bundling has moved that.
setWorkerUrl('/maplibre-gl-worker.mjs');

const CHECK_MS = 1500;

/** What the island leaves free, which is where things are centered. */
function paddingFor(covered: number) {
  if (!isWide()) return { top: 76, right: 24, bottom: covered + 32, left: 24 };
  const island = covered > 0 ? ISLAND.gap + ISLAND.width : 0;
  return { top: 72, right: 88, bottom: 40, left: island + 32 };
}

const stanceOf = (m: MapLibreMap): Camera => ({
  center: m.getCenter().toArray(),
  zoom: m.getZoom(),
  bearing: m.getBearing(),
});

/** What stays where it is while somebody zooms: the place under the pointer, or a followed aircraft. */
function zoomAround(m: MapLibreMap, what: 'center' | 'pointer') {
  const options = what === 'center' ? ({ around: 'center' } as const) : undefined;
  for (const gesture of [m.scrollZoom, m.touchZoomRotate]) {
    gesture.disable();
    gesture.enable(options);
  }
}

export function SkyMap({
  glide,
  selected,
  label,
  trail,
  ways,
  corridors,
  origin,
  destination,
  covered,
  userLocation,
  onSelect,
  onBounds,
  onFollowChange,
  ref,
}: SkyMapProps) {
  const client = useClient();
  const palette = useMapPalette();
  const { ground, callsigns, altitudeColors } = useSettings();
  const box = useRef<HTMLDivElement>(null);
  const following = useRef<string | null>(null);
  const [map, setMap] = useState<MapLibreMap | null>(null);
  const [loads, setLoads] = useState(0);
  const [start] = useState(() => lastView.get() ?? FIRST_VIEW);
  const [look] = useState(() => new Look(start.zoom, start.center[1]));
  const style = client.url(
    palette.dark ? client.info.map.darkStyleUrl : client.info.map.lightStyleUrl
  );

  /** Where the map was when somebody took hold of it. */
  const held = useRef<Camera | null>(null);

  const startFollowing = (hex: string) => {
    following.current = hex;
    onFollowChange(true);
    if (map) zoomAround(map, 'center');
  };
  const stopFollowing = () => {
    if (!following.current) return;
    following.current = null;
    onFollowChange(false);
    if (map) zoomAround(map, 'pointer');
  };
  /** Glides back over the followed aircraft when it is further off than this part of the map. */
  const backToIt = (share: number, duration: number) => {
    const drawn = following.current && glide.get(following.current, serverNow());
    if (!drawn || !map) return;
    const off = map.project(drawn.position).dist(map.project(map.getCenter()));
    const { clientWidth: w, clientHeight: h } = map.getContainer();
    if (off < Math.min(w, h) * share) return;
    map.easeTo({ center: drawn.position, padding: paddingFor(covered), duration });
  };

  useImperativeHandle(ref, () => ({
    follow(hex) {
      const drawn = glide.get(hex, serverNow());
      if (!drawn || !map) return;
      startFollowing(hex);
      map.easeTo({
        center: drawn.position,
        zoom: Math.max(map.getZoom(), 7.5),
        padding: paddingFor(covered),
        duration: 700,
      });
    },
    showRoute(points) {
      if (points.length < 2 || !map) return;
      stopFollowing();
      const path = unwrap(points.slice(1).flatMap((p, i) => greatCircle(points[i]!, p)));
      // fitBounds adds its padding to the map's own.
      map.setPadding({ top: 0, right: 0, bottom: 0, left: 0 });
      map.fitBounds(boundsOf(path) as LngLatBoundsLike, {
        padding: paddingFor(covered),
        bearing: map.getBearing(),
        duration: 1100,
      });
    },
    faceNorth() {
      map?.easeTo({ bearing: 0, duration: 400 });
    },
    zoomBy(step) {
      map?.easeTo({ zoom: map.getZoom() + step, duration: 300 });
    },
    goTo(center, zoom) {
      stopFollowing();
      map?.flyTo({ center, zoom, padding: paddingFor(covered), duration: 1400 });
    },
  }));

  const arrived = useEffectEvent((m: MapLibreMap) => {
    const { lng, lat } = m.getCenter().wrap();
    setBearing(m.getBearing());
    const bounds = m.getBounds().toArray().flat() as Bounds;
    look.settle(m.getZoom(), lat, bounds);
    lastView.set({ center: [lng, lat], zoom: m.getZoom() });
    onBounds(bounds);
  });
  const taken = useEffectEvent((m: MapLibreMap) => {
    held.current ??= stanceOf(m);
    look.hold();
  });
  const released = useEffectEvent((m: MapLibreMap) => {
    const from = held.current;
    held.current = null;
    if (!from) return;
    // Zooming goes on around the aircraft. To look elsewhere, people drag.
    if (movedAway(from, stanceOf(m), m.getContainer().clientWidth)) stopFollowing();
    else backToIt(0.04, 450);
  });

  /** The aircraft nearest to a click, with more room for a finger than for a mouse. */
  const under = ({ target: m, point }: MapMouseEvent, reach: number) => {
    if (!m.getLayer('traffic')) return null;
    const hits = m.queryRenderedFeatures(
      [
        [point.x - reach, point.y - reach],
        [point.x + reach, point.y + reach],
      ],
      { layers: ['traffic', 'chosen'] }
    );
    const near = hits.map((hit) => {
      const at = m.project((hit.geometry as GeoJSON.Point).coordinates as Position);
      return { hex: hit.properties.hex as string, far: at.dist(point) };
    });
    return near.sort((a, b) => a.far - b.far)[0]?.hex ?? null;
  };
  const pressed = useEffectEvent((event: MapMouseEvent) => {
    const coarse = window.matchMedia('(pointer: coarse)').matches;
    onSelect(under(event, coarse ? 20 : 9));
  });
  const pointed = useEffectEvent((event: MapMouseEvent) => {
    event.target.getCanvas().style.cursor = under(event, 9) ? 'pointer' : '';
  });

  const first = useRef(style);
  useEffect(() => {
    const m = new MapLibreMap({
      container: box.current!,
      style: first.current,
      center: start.center,
      zoom: start.zoom,
      minZoom: FURTHEST_OUT,
      maxZoom: 16,
      // The map turns but never tilts, as in the apps.
      maxPitch: 0,
      touchPitch: false,
      pitchWithRotate: false,
      attributionControl: false,
      locale: { 'Map.Title': 'Map of aircraft' },
    });
    m.on('style.load', () => setLoads((n) => n + 1));
    m.on('load', () => arrived(m));
    m.on('movestart', (event) => event.originalEvent && taken(m));
    m.on('moveend', () => {
      arrived(m);
      released(m);
    });
    m.on('rotate', () => setBearing(m.getBearing()));
    m.on('move', () => look.pass(m.getBounds().toArray().flat() as Bounds));
    m.on('click', (event) => pressed(event));
    m.on('mousemove', (event) => pointed(event));
    m.on('error', ({ error }) => mapProblem('error', error.message));
    setMap(m);
    return () => {
      setMap(null);
      m.remove();
    };
  }, [start, look]);

  const styled = useRef(style);
  useEffect(() => {
    if (!map || styled.current === style) return;
    styled.current = style;
    map.setStyle(style);
  }, [map, style]);

  // While following: when the aircraft has drifted a fair way off, glide back over it. Re-centering
  // on every frame would pin it in place and make the ground slide, which hides that it is flying.
  useEffect(() => {
    const timer = setInterval(() => {
      if (!held.current) backToIt(0.18, 1200);
    }, CHECK_MS);
    return () => clearInterval(timer);
  });

  useEffect(() => {
    if (!map || !userLocation) return;
    const element = document.createElement('div');
    element.className = 'here';
    element.title = 'You are here';
    const marker = new Marker({ element });
    const watch = navigator.geolocation.watchPosition(({ coords }) => {
      marker.setLngLat([coords.longitude, coords.latitude]).addTo(map);
    });
    return () => {
      navigator.geolocation.clearWatch(watch);
      marker.remove();
    };
  }, [map, userLocation]);

  return (
    <div className="pt" style={{ position: 'absolute', inset: 0, background: palette.land }}>
      <div ref={box} style={{ position: 'absolute', inset: 0 }} />
      {map && loads > 0 ? (
        <Sky
          map={map}
          style={loads}
          glide={glide}
          palette={palette}
          look={look}
          selected={selected}
          label={label}
          trail={trail}
          ways={ways}
          corridors={corridors}
          origin={origin}
          destination={destination}
          ground={ground}
          callsigns={callsigns}
          altitudeColors={altitudeColors}
        />
      ) : null}
    </div>
  );
}
