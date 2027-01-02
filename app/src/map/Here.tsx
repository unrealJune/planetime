import { GeoJSONSource, Layer } from '@maplibre/maplibre-react-native';
import * as Location from 'expo-location';
import { useEffect, useState } from 'react';

const BLUE = '#3B82F6';

/**
 * Where you are. MapLibre has a dot of its own for Android, but that one starts an animation with every fix, moved or
 * not, and keeps the whole map drawing at full speed for as long as it is there (maplibre-native#4821). This one costs
 * nothing until you have gone somewhere.
 */
export function Here() {
  const [at, setAt] = useState<[number, number] | null>(null);
  useEffect(() => {
    let watch: Location.LocationSubscription | null = null;
    let gone = false;
    Location.watchPositionAsync(
      { accuracy: Location.Accuracy.Balanced, distanceInterval: 15, timeInterval: 5000 },
      ({ coords }) => setAt([coords.longitude, coords.latitude])
    ).then(
      (started) => (gone ? started.remove() : (watch = started)),
      // Location is off. The button for it says so when somebody asks.
      () => {}
    );
    return () => {
      gone = true;
      watch?.remove();
    };
  }, []);
  if (!at) return null;
  return (
    <GeoJSONSource id="here" data={{ type: 'Point', coordinates: at }}>
      <Layer
        id="here-around"
        type="circle"
        paint={{ 'circle-radius': 18, 'circle-color': BLUE, 'circle-opacity': 0.2 }}
      />
      <Layer
        id="here"
        type="circle"
        paint={{
          'circle-radius': 7,
          'circle-color': BLUE,
          'circle-stroke-color': '#FFFFFF',
          'circle-stroke-width': 2.5,
        }}
      />
    </GeoJSONSource>
  );
}
