import type { GeoJSONSource, Map as MapLibreMap } from 'maplibre-gl';
import { useEffect, useEffectEvent, useRef } from 'react';

import { type SkyLayer, skyLayers, SOURCES } from '@/map/layers';
import type { MapPalette } from '@/map/palette';
import { type TrafficProps, useTraffic } from '@/map/useTraffic';

interface Props extends TrafficProps {
  map: MapLibreMap;
  /** Goes up each time a style has loaded, which takes the layers of the last one with it. */
  style: number;
  palette: MapPalette;
  label: string | null;
  callsigns: boolean;
}

/** Everything that flies, on a map in a browser. It draws nothing itself. */
export function Sky({ map, style, palette, label, callsigns, ...props }: Props) {
  const data = useTraffic(props);
  const layers = skyLayers({ palette, label, callsigns, altitudeColors: props.altitudeColors });

  const build = useEffectEvent(() => {
    for (const source of SOURCES) {
      if (map.getSource(source)) continue;
      map.addSource(source, {
        type: 'geojson',
        data: data[source],
        ...(source === 'flown' && { tolerance: 0.2 }),
      });
    }
    for (const layer of layers) if (!map.getLayer(layer.id)) map.addLayer(layer);
  });
  useEffect(() => build(), [map, style]);

  const sent = useRef<Partial<typeof data>>({});
  useEffect(() => {
    for (const source of SOURCES) {
      const there = map.getSource<GeoJSONSource>(source);
      if (!there || sent.current[source] === data[source]) continue;
      there.setData(data[source]);
      sent.current[source] = data[source];
    }
  });

  const look = JSON.stringify(layers);
  useEffect(() => {
    for (const { id, layout, paint } of JSON.parse(look) as SkyLayer[]) {
      if (!map.getLayer(id)) continue;
      // MapLibre compares each with what it has, so what is the same costs nothing.
      for (const [name, value] of Object.entries(layout ?? {}))
        map.setLayoutProperty(id, name as never, value as never);
      for (const [name, value] of Object.entries(paint ?? {}))
        map.setPaintProperty(id, name as never, value as never);
    }
  }, [map, style, look]);

  return null;
}
