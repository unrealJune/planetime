import {
  Camera,
  type CameraRef,
  LogManager,
  Map as MapView,
} from '@maplibre/maplibre-react-native';
import { useEffect, useImperativeHandle, useRef, useState } from 'react';
import { PixelRatio, Platform, StyleSheet, Text, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { type Camera as Stance, frame, movedAway, pointsBetween } from '@/core/follow';
import { type Bounds, boundsOf, greatCircle, type Position, unwrap } from '@/core/geo';
import { Look } from '@/core/look';
import { useClient } from '@/data/session';
import { useSettings } from '@/data/settings';
import { serverNow } from '@/data/sky';
import { lastView } from '@/data/view';

import { useMapPalette } from './palette';
import { setBearing } from './bearing';
import { Here } from './Here';
import { FIRST_VIEW, FURTHEST_OUT, type SkyMapProps } from './mapProps';
import { attachPlanes } from './planes';
import { mapProblem } from './problems';
import { Traffic } from './Traffic';

const CHECK_MS = 1500;
/** How far from an aircraft a tap may be and still mean it, in points. */
const FINGER = 24;

LogManager.onLog(({ level, message }) => {
  if (level === 'error' || level === 'warn') mapProblem(level, message);
  return false;
});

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
  const insets = useSafeAreaInsets();
  const window = useWindowDimensions();
  const camera = useRef<CameraRef>(null);
  const following = useRef<string | null>(null);
  const [start] = useState(() => lastView.get() ?? FIRST_VIEW);
  const [look] = useState(() => new Look(start.zoom, start.center[1]));
  const at = useRef<Stance>({ center: start.center as Position, zoom: start.zoom, bearing: 0 });

  /** The aircraft nearest to a tap, if it is near enough to be meant. */
  const aircraftAt = (spot: Position): string | null => {
    let [hex, nearest]: [string | null, number] = [null, FINGER];
    for (const { aircraft, position } of glide.all(serverNow())) {
      if (aircraft.onGround && !ground) continue;
      const off = pointsBetween(spot, position, at.current.zoom);
      if (off < nearest) [hex, nearest] = [aircraft.hex, off];
    }
    return hex;
  };

  const padding = { top: insets.top + HEADROOM, left: 24, right: 24, bottom: covered + 32 };

  const stopFollowing = () => {
    if (!following.current) return;
    following.current = null;
    onFollowChange(false);
  };

  /** Glides back over the followed aircraft when it is further off than this part of the width. */
  const backToIt = (off: number, duration: number) => {
    const drawn = following.current && glide.get(following.current, serverNow());
    if (!drawn) return;
    if (pointsBetween(at.current.center, drawn.position, at.current.zoom) < window.width * off)
      return;
    camera.current?.easeTo({ center: drawn.position, padding, duration });
  };

  useImperativeHandle(ref, () => ({
    follow(hex) {
      const drawn = glide.get(hex, serverNow());
      if (!drawn) return;
      following.current = hex;
      onFollowChange(true);
      camera.current?.easeTo({
        center: drawn.position,
        zoom: Math.max(at.current.zoom, 7.5),
        padding,
        duration: 700,
      });
    },
    showRoute(points) {
      if (points.length < 2) return;
      following.current = null;
      onFollowChange(false);
      const path = unwrap(points.slice(1).flatMap((p, i) => greatCircle(points[i]!, p)));
      const room = { ...window, covered: { ...padding, left: 48, right: 48 } };
      camera.current?.easeTo({
        ...frame(boundsOf(path), room, FURTHEST_OUT),
        padding: { top: 0, right: 0, bottom: 0, left: 0 },
        duration: 1100,
      });
    },
    faceNorth() {
      camera.current?.setStop({ bearing: 0, duration: 400, easing: 'ease' });
    },
    goTo(center, zoom) {
      stopFollowing();
      camera.current?.flyTo({ center, zoom, padding, duration: 1400 });
    },
  }));

  // While following: when the aircraft has drifted a fair way off, glide back over it. Re-centering
  // on every frame would pin it in place and make the ground slide, which hides that it is flying.
  useEffect(() => {
    const timer = setInterval(() => {
      if (!look.held) backToIt(0.18, 1200);
    }, CHECK_MS);
    return () => clearInterval(timer);
  });

  return (
    <View style={StyleSheet.absoluteFill}>
      <MapView
        style={[StyleSheet.absoluteFill, { backgroundColor: palette.land }]}
        mapStyle={client.url(
          palette.dark ? client.info.map.darkStyleUrl : client.info.map.lightStyleUrl
        )}
        touchPitch={false}
        logo={false}
        attribution={false}
        // The controls have their own.
        compass={false}
        onDidFinishLoadingStyle={attachPlanes}
        onPress={({ nativeEvent }) => onSelect(aircraftAt(nativeEvent.lngLat as Position))}
        onRegionWillChange={({ nativeEvent }) => {
          if (nativeEvent.userInteraction) look.hold();
        }}
        onRegionIsChanging={({ nativeEvent }) => {
          look.pass(nativeEvent.bounds as Bounds);
          setBearing(nativeEvent.bearing);
        }}
        onRegionDidChange={({ nativeEvent: { center, zoom, bounds, bearing } }) => {
          const from = at.current;
          at.current = { center: center as Position, zoom, bearing };
          const { held } = look;
          look.settle(zoom, center[1]!, bounds as Bounds);
          if (held) {
            // Zooming goes on around the aircraft. To look elsewhere, people drag.
            if (movedAway(from, at.current, window.width)) stopFollowing();
            else backToIt(0.04, 450);
          }
          setBearing(bearing);
          lastView.set({ center: center as [number, number], zoom });
          onBounds(bounds as Bounds);
        }}
        preferredFramesPerSecond={PixelRatio.get() > 2 ? 120 : 60}
      >
        <Camera
          ref={camera}
          minZoom={FURTHEST_OUT}
          maxZoom={16}
          initialViewState={{ center: start.center, zoom: start.zoom }}
        />
        {userLocation && <Here />}
        <Traffic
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
      </MapView>
      {/* Their licenses ask for it, and ask that it can be seen. */}
      <Text
        style={[
          styles.credit,
          {
            bottom: (covered || insets.bottom + CREDIT_ABOVE) + 6,
            color: palette.label,
            textShadowColor: palette.halo,
          },
        ]}
        allowFontScaling={false}
      >
        © OpenMapTiles © OpenStreetMap
      </Text>
    </View>
  );
}

/** Clear of the search bar, which is at the bottom on an iPhone and at the top on Android. */
const CREDIT_ABOVE = Platform.OS === 'ios' ? 68 : 0;
/** For the label over an aircraft, and on Android the search bar that the label has to clear. */
const HEADROOM = Platform.OS === 'android' ? 124 : 64;

const styles = StyleSheet.create({
  credit: {
    position: 'absolute',
    left: 24,
    fontSize: 10,
    opacity: 0.55,
    pointerEvents: 'none',
    textShadowRadius: 2,
  },
});
