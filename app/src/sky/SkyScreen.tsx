import * as Haptics from 'expo-haptics';
import * as Location from 'expo-location';
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useEffectEvent, useMemo, useRef, useState } from 'react';
import { Linking, Platform, StyleSheet, useColorScheme, View } from 'react-native';

import type { Aircraft, Airport, TrailPoint } from '@/core/api';
import { titleOf } from '@/core/describe';
import type { Bounds, Position } from '@/core/geo';
import { waysOf } from '@/core/path';
import { useCorridors } from '@/data/corridors';
import { serverNow, useDetail, useSky } from '@/data/sky';
import { FlightSheet } from '@/flight/FlightSheet';
import { useMapPalette } from '@/map/palette';
import type { SkyMapRef } from '@/map/mapProps';
import { SkyMap } from '@/map/SkyMap';
import { OptionsSheet } from '@/options/OptionsSheet';
import { SearchSheet } from '@/search/SearchSheet';
import { TopBar } from '@/ui/TopBar';

import { Controls } from './Controls';
import { useSheets } from './sheets';
import { useBack } from './useBack';

const NO_TRAIL: TrailPoint[] = [];

export type Focus = 'aircraft' | 'route' | 'free';

export function SkyScreen() {
  const map = useRef<SkyMapRef>(null);
  const palette = useMapPalette();
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [selected, setSelected] = useState<Aircraft | null>(null);
  const [focus, setFocus] = useState<Focus>('free');
  const [covered, setCovered] = useState(0);
  const [located, setLocated] = useState(false);
  const sheets = useSheets();
  const { glide, feed, trouble } = useSky(bounds);
  const { detail, lost } = useDetail(selected?.hex ?? null, glide);
  const corridors = useCorridors(bounds);
  const ways = useMemo(() => waysOf(detail), [detail]);
  const aircraft = detail?.aircraft ?? selected;
  const system = useColorScheme();
  // Behind the status bar is the map, except where search takes the whole screen.
  const behind =
    Platform.OS === 'android' && sheets.isOpen('search') ? system === 'dark' : palette.dark;

  useEffect(() => {
    Location.getForegroundPermissionsAsync().then((p) => setLocated(p.granted));
  }, []);

  const select = (next: Aircraft | null) => {
    if (next?.hex === selected?.hex) {
      if (next) map.current?.follow(next.hex);
      return;
    }
    setSelected(next);
    if (!next) {
      setFocus('free');
      sheets.show(null);
      return;
    }
    Haptics.selectionAsync();
    glide.update([next], serverNow());
    sheets.show('flight');
  };

  const hex = selected?.hex;
  const sheetUp = covered > 0;
  useEffect(() => {
    // Once the sheet's height is known, so the aircraft lands in the middle of what is left.
    if (hex && sheetUp) map.current?.follow(hex);
  }, [hex, sheetUp]);

  // planetime://?hex=ab88b6 opens one aircraft.
  const linked = useLocalSearchParams<{ hex?: string }>().hex?.toLowerCase();
  const { detail: fromLink } = useDetail(linked && linked !== selected?.hex ? linked : null, glide);
  const openLinked = useEffectEvent((found: Aircraft) => {
    map.current?.goTo([found.lon, found.lat], 9);
    select(found);
  });
  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- it answers the server, not a render
    if (fromLink) openLinked(fromLink.aircraft);
  }, [fromLink]);
  // Once it is open the link is used up, so that the same one works again later.
  useEffect(() => {
    if (linked && linked === hex) router.setParams({ hex: undefined });
  }, [linked, hex]);

  const flight = detail?.flight ?? null;
  const toggleRoute = () => {
    if (!aircraft) return;
    if (focus === 'route') {
      map.current?.follow(aircraft.hex);
      return;
    }
    const here = glide.get(aircraft.hex, serverNow())?.position ?? [aircraft.lon, aircraft.lat];
    const ends = [flight?.origin, flight?.destination].map(
      (a) => a && ([a.lon, a.lat] as Position)
    );
    const { before, ahead } = ways ?? { before: [], ahead: [] };
    map.current?.showRoute(
      [ends[0], ...before, here as Position, ...ahead, ends[1]].filter((p) => p != null)
    );
    setFocus('route');
  };

  const locate = async () => {
    Haptics.impactAsync(Haptics.ImpactFeedbackStyle.Light);
    const permission = await Location.requestForegroundPermissionsAsync();
    setLocated(permission.granted);
    if (!permission.granted) {
      // A browser asks by itself, and has no settings page to open.
      if (!permission.canAskAgain && Platform.OS !== 'web') Linking.openSettings();
      return;
    }
    const fix =
      (await Location.getLastKnownPositionAsync({ maxAge: 10 * 60_000 })) ??
      (await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced }));
    map.current?.goTo([fix.coords.longitude, fix.coords.latitude], 9.5);
  };

  useBack(sheets.coming != null && !linked, () =>
    sheets.isOpen('flight') ? select(null) : sheets.show(null)
  );

  const showAirport = (airport: Airport) => {
    setSelected(null);
    sheets.show(null);
    map.current?.goTo([airport.lon, airport.lat], 11);
  };

  const showFound = (found: Aircraft) => {
    map.current?.goTo([found.lon, found.lat], 9);
    select(found);
  };

  return (
    <View style={[StyleSheet.absoluteFill, { backgroundColor: palette.land }]}>
      <TopBar style={behind ? 'light' : 'dark'} />
      <SkyMap
        ref={map}
        glide={glide}
        selected={selected?.hex ?? null}
        label={aircraft && (aircraft.callsign ?? titleOf(aircraft, detail))}
        trail={detail?.trail ?? NO_TRAIL}
        ways={ways}
        corridors={corridors}
        origin={flight?.origin ?? null}
        destination={flight?.destination ?? null}
        covered={covered}
        userLocation={located}
        onSelect={(hex) => {
          const next = hex ? glide.get(hex, serverNow())?.aircraft : null;
          select(next ?? null);
        }}
        onBounds={setBounds}
        onFollowChange={(following) => setFocus(following ? 'aircraft' : 'free')}
      />
      <Controls
        dark={palette.dark}
        feed={feed}
        trouble={trouble}
        search={sheets.showing == null ? 'bar' : sheets.showing === 'flight' ? 'button' : null}
        covered={covered}
        onSearch={() => sheets.show('search')}
        onOptions={() => sheets.show('options')}
        onLocate={locate}
        onNorth={() => map.current?.faceNorth()}
        onZoom={(step) => map.current?.zoomBy?.(step)}
      />
      <FlightSheet
        open={sheets.isOpen('flight') && aircraft != null}
        aircraft={aircraft}
        detail={detail}
        lost={lost}
        focus={focus}
        onRoute={toggleRoute}
        onCovered={setCovered}
        onClose={() => select(null)}
        onGone={() => {
          setCovered(0);
          sheets.gone('flight', null);
        }}
      />
      <SearchSheet
        open={sheets.isOpen('search')}
        onAircraft={showFound}
        onAirport={showAirport}
        onClose={() => sheets.show(null)}
        onGone={() => sheets.gone('search', selected ? 'flight' : null)}
      />
      <OptionsSheet
        open={sheets.isOpen('options')}
        onClose={() => sheets.show(null)}
        onGone={() => sheets.gone('options', selected ? 'flight' : null)}
      />
    </View>
  );
}
