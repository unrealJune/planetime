import { GeoJSONSource, Layer } from '@maplibre/maplibre-react-native';
import type { ComponentProps } from 'react';

import { skyLayers, SOURCES } from './layers';
import type { MapPalette } from './palette';
import { type TrafficProps, useTraffic } from './useTraffic';

interface Props extends TrafficProps {
  palette: MapPalette;
  label: string | null;
  callsigns: boolean;
  onSelect: (hex: string) => void;
}

/** Everything that flies, apart from the rest of the screen because it redraws on its own clock. */
export function Traffic({ palette, label, callsigns, onSelect, ...props }: Props) {
  const data = useTraffic(props);
  const layers = skyLayers({ palette, label, callsigns, altitudeColors: props.altitudeColors });
  return SOURCES.map((source) => (
    <GeoJSONSource
      key={source}
      id={source}
      data={data[source]}
      tolerance={source === 'flown' ? 0.2 : undefined}
      onPress={
        source === 'traffic'
          ? (event) => {
              event.stopPropagation();
              const hex = event.nativeEvent.features[0]?.properties?.hex;
              if (typeof hex === 'string') onSelect(hex);
            }
          : undefined
      }
    >
      {layers
        .filter((layer) => layer.source === source)
        .map((layer) => (
          <Layer key={layer.id} {...(layer as ComponentProps<typeof Layer>)} />
        ))}
    </GeoJSONSource>
  ));
}
