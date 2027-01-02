import { GeoJSONSource, Layer } from '@maplibre/maplibre-react-native';
import { type ComponentProps, memo, useMemo } from 'react';

import { type SkyLayer, skyLayers, type SkySource, SOURCES } from './layers';
import type { MapPalette } from './palette';
import { usePlanes } from './planes';
import { type TrafficProps, useTraffic } from './useTraffic';

interface Props extends TrafficProps {
  palette: MapPalette;
  label: string | null;
}

/** Everything that flies, apart from the rest of the screen because it redraws on its own clock. */
export function Traffic({ palette, label, ...props }: Props) {
  const { callsigns, altitudeColors } = props;
  usePlanes({ palette, ...props });
  const data = useTraffic({ ...props, planesElsewhere: true });
  const layers = useMemo(() => {
    const all = skyLayers({ palette, label, callsigns, altitudeColors, planesElsewhere: true });
    return SOURCES.map((source) => all.filter((layer) => layer.source === source));
  }, [palette, label, callsigns, altitudeColors]);
  return SOURCES.map((source, i) => (
    <Source key={source} id={source} data={data[source]} layers={layers[i]!} />
  ));
}

interface SourceProps {
  id: SkySource;
  data: GeoJSON.FeatureCollection;
  layers: SkyLayer[];
}

/** On its own, because the map gets all of `data` as text each time this renders, and most of it rarely changes. */
const Source = memo(function Source({ id, data, layers }: SourceProps) {
  return (
    <GeoJSONSource id={id} data={data} tolerance={id === 'flown' ? 0.2 : undefined}>
      {layers.map((layer) => (
        <Layer key={layer.id} {...(layer as ComponentProps<typeof Layer>)} />
      ))}
    </GeoJSONSource>
  );
});
