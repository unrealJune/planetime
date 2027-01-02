import {
  Box,
  Column,
  FilledTonalIconButton,
  Icon,
  RNHostView,
  Row,
  Shape,
  Surface,
  Text,
} from '@expo/ui/jetpack-compose';
import {
  clickable,
  fillMaxWidth,
  padding,
  verticalScroll,
  weight,
} from '@expo/ui/jetpack-compose/modifiers';
import { Image } from 'expo-image';
import { useEffect, useState } from 'react';
import { Linking, StyleSheet, useColorScheme, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import type { Aircraft, Airport, Detail } from '@/core/api';
import { emergencyOf, statusOf, subtitleOf, titleOf } from '@/core/describe';
import { altitude, speed, track } from '@/core/units';
import { useClient } from '@/data/session';
import { useSettings } from '@/data/settings';
import { serverNow, useLivery, usePhoto } from '@/data/sky';
import { Segment, Segments } from '@/ui/Segments';
import { symbols } from '@/ui/symbols';
import { ThemedHost, useColors } from '@/ui/theme';

import { StandardSheet } from '../../modules/planetime-sheet';
import { FlightProfile, PROFILE_HEIGHT } from './FlightProfile';
import { Logo } from './Logo';
import type { FlightSheetProps } from './props';
import { factsOf, type Leg, legsOf, liveryWords, routeNoteOf } from './rows';
import { RouteBoard, useBoardSize, useTextRoom } from './RouteBoard';
import { useProfile } from './useProfile';

const MARGINS = 32;
// Drag handle, heading and figures: what the small size shows, above the navigation bar.
const SMALL = 214;
/** What a route adds to that, apart from its board. */
const ROUTE = 66;

/** One aircraft, in a standard bottom sheet: the map stays live beside it. */
export function FlightSheet(props: FlightSheetProps) {
  const { aircraft, detail, onCovered } = props;
  const insets = useSafeAreaInsets();
  const hasRoute = detail?.flight?.origin != null || detail?.flight?.destination != null;
  const board = useBoardSize(MARGINS);
  const base = SMALL + useTextRoom(hasRoute ? 124 : 92);
  const small = hasRoute ? base + ROUTE + board.height : base;
  const [mounted, setMounted] = useState(false);
  if (props.open && !mounted) setMounted(true);

  useEffect(() => {
    if (props.open) onCovered(small + insets.bottom);
  }, [props.open, small, insets.bottom, onCovered]);

  if (!mounted) return null;
  return (
    <View style={StyleSheet.absoluteFill} pointerEvents="box-none">
      <ThemedHost style={styles.fill} pointerEvents="box-none">
        <StandardSheet
          open={props.open}
          smallHeight={small}
          onCloseRequest={props.onClose}
          onHidden={() => {
            // Another aircraft was tapped while this was on its way out, so it is coming back up.
            if (props.open) return;
            setMounted(false);
            props.onGone();
          }}
        >
          {aircraft ? <Content {...props} aircraft={aircraft} /> : <Box />}
        </StandardSheet>
      </ThemedHost>
    </View>
  );
}

function Content({
  aircraft: a,
  detail,
  lost,
  focus,
  onRoute,
  onClose,
}: FlightSheetProps & { aircraft: Aircraft }) {
  const colors = useColors();
  const insets = useSafeAreaInsets();
  const { units } = useSettings();
  const flight = detail?.flight;
  const hasRoute = flight?.origin != null || flight?.destination != null;
  const emergency = emergencyOf(a);
  const note = routeNoteOf(detail);
  const legs = legsOf(detail);

  return (
    <Column
      verticalArrangement={{ spacedBy: 16 }}
      modifiers={[fillMaxWidth(), verticalScroll(), padding(16, 0, 16, insets.bottom + 24)]}
    >
      <Row
        verticalAlignment="center"
        horizontalArrangement={{ spacedBy: 12 }}
        modifiers={[fillMaxWidth(), padding(4, 0, 0, 0)]}
      >
        <Logo airline={flight?.airline ?? null} shape={a.shape} />
        <Column modifiers={[weight(1)]}>
          <Text style={{ typography: 'titleLarge', fontWeight: '700' }} maxLines={1}>
            {titleOf(a, detail)}
          </Text>
          <Text
            style={{ typography: 'bodyMedium' }}
            color={colors.onSurfaceVariant}
            maxLines={1}
            overflow="ellipsis"
          >
            {subtitleOf(a, detail)}
          </Text>
        </Column>
        <Row>
          {hasRoute ? (
            <FilledTonalIconButton onClick={onRoute}>
              <Icon
                source={focus === 'route' ? symbols.flight : symbols.route}
                size={24}
                contentDescription={focus === 'route' ? 'Follow the aircraft' : 'Show the route'}
              />
            </FilledTonalIconButton>
          ) : null}
          <FilledTonalIconButton onClick={onClose}>
            <Icon source={symbols.close} size={24} contentDescription="Close" />
          </FilledTonalIconButton>
        </Row>
      </Row>

      {hasRoute ? <Route detail={detail} /> : null}

      <Row horizontalArrangement={{ spacedBy: 2 }} modifiers={[fillMaxWidth()]}>
        {[
          ['Altitude', altitude(a.altitude, a.onGround, units)],
          ['Speed', speed(a.speed, units)],
          ['Track', track(a.track)],
        ].map(([label, value], i) => (
          <Segment key={label} index={i} count={3} across modifiers={[weight(1)]}>
            <Column
              horizontalAlignment="center"
              verticalArrangement={{ spacedBy: 2 }}
              modifiers={[fillMaxWidth(), padding(4, 14, 4, 14)]}
            >
              <Text style={{ typography: 'labelMedium' }} color={colors.onSurfaceVariant}>
                {label}
              </Text>
              <Text style={{ typography: 'titleLarge', fontWeight: '600' }} maxLines={1}>
                {value}
              </Text>
            </Column>
          </Segment>
        ))}
      </Row>

      {emergency ? (
        <Surface
          color={colors.errorContainer}
          contentColor={colors.onErrorContainer}
          shape={Shape.RoundedCorner({
            cornerRadii: { topStart: 20, topEnd: 20, bottomStart: 20, bottomEnd: 20 },
          })}
          modifiers={[fillMaxWidth()]}
        >
          <Row
            verticalAlignment="center"
            horizontalArrangement={{ spacedBy: 12 }}
            modifiers={[padding(16, 14, 16, 14)]}
          >
            <Icon source={symbols.warning} size={24} />
            <Text style={{ typography: 'titleSmall' }}>{emergency}</Text>
          </Row>
        </Surface>
      ) : null}

      <Text
        style={{ typography: 'bodyMedium', textAlign: 'center' }}
        color={colors.onSurfaceVariant}
        modifiers={[fillMaxWidth()]}
      >
        {statusOf(a, detail, lost, serverNow())}
      </Text>

      {legs.length > 0 ? (
        <Row horizontalArrangement={{ spacedBy: 2 }} modifiers={[fillMaxWidth()]}>
          {legs.map((leg, i) => (
            <Segment key={leg.title} index={i} count={legs.length} across modifiers={[weight(1)]}>
              <LegTile leg={leg} />
            </Segment>
          ))}
        </Row>
      ) : null}

      <Climb detail={detail} />

      {note ? (
        <Text style={{ typography: 'bodySmall' }} color={colors.onSurfaceVariant}>
          {note}
        </Text>
      ) : null}

      <Segments>
        {factsOf(a, detail, units).map((row) => (
          <Row
            key={row.label}
            verticalAlignment="center"
            horizontalArrangement={{ spacedBy: 16 }}
            modifiers={[fillMaxWidth(), padding(20, 16, 20, 16)]}
          >
            <Text
              style={{ typography: 'bodyLarge' }}
              color={colors.onSurfaceVariant}
              modifiers={[weight(1)]}
            >
              {row.label}
            </Text>
            <Text style={{ typography: 'bodyLarge', fontWeight: '500', textAlign: 'end' }}>
              {row.value}
            </Text>
          </Row>
        ))}
      </Segments>

      <Airframe aircraft={a} detail={detail} />
    </Column>
  );
}

/** How high it was and will be, along the way. */
function Climb({ detail }: { detail: Detail | null }) {
  const colors = useColors();
  const window = useWindowDimensions();
  const size = { width: Math.min(window.width, 640) - MARGINS - 32, height: PROFILE_HEIGHT };
  const dark = useColorScheme() === 'dark';
  const profile = useProfile(detail, size, dark, dark ? '#1D2024' : '#F3F3FA');
  if (!profile) return null;
  return (
    <Segments>
      <Column
        verticalArrangement={{ spacedBy: 10 }}
        modifiers={[fillMaxWidth(), padding(16, 14, 16, 14)]}
      >
        <Row horizontalArrangement={{ spacedBy: 12 }} modifiers={[fillMaxWidth()]}>
          <Text
            style={{ typography: 'labelMedium' }}
            color={colors.onSurfaceVariant}
            modifiers={[weight(1)]}
          >
            {profile.title}
          </Text>
          <Text style={{ typography: 'labelMedium' }} color={colors.onSurfaceVariant}>
            {profile.highest}
          </Text>
        </Row>
        <RNHostView matchContents>
          <FlightProfile picture={profile.picture} label={profile.label} size={size} />
        </RNHostView>
        {profile.note ? (
          <Text style={{ typography: 'bodySmall' }} color={colors.onSurfaceVariant}>
            {profile.note}
          </Text>
        ) : null}
      </Column>
    </Segments>
  );
}

function LegTile({ leg }: { leg: Leg }) {
  const colors = useColors();
  return (
    <Column
      verticalArrangement={{ spacedBy: 2 }}
      modifiers={[fillMaxWidth(), padding(20, 16, 20, 16)]}
    >
      <Text style={{ typography: 'labelMedium' }} color={colors.onSurfaceVariant}>
        {leg.title}
      </Text>
      <Text style={{ typography: 'headlineSmall', fontWeight: '600' }}>{leg.time}</Text>
      {leg.note ? (
        <Text style={{ typography: 'labelLarge' }} color={leg.late ? colors.error : colors.primary}>
          {leg.note}
        </Text>
      ) : null}
    </Column>
  );
}

/** What has been flown is a wave, what is left is a line, and the aircraft is where they meet. */
function Route({ detail }: { detail: Detail | null }) {
  const size = useBoardSize(MARGINS);
  return (
    <Column verticalArrangement={{ spacedBy: 8 }}>
      <RNHostView matchContents>
        <RouteBoard detail={detail} size={size} />
      </RNHostView>
      <Row
        horizontalArrangement={{ spacedBy: 8 }}
        modifiers={[fillMaxWidth(), padding(4, 0, 4, 0)]}
      >
        <AirportName airport={detail?.flight?.origin ?? null} align="start" />
        <AirportName airport={detail?.flight?.destination ?? null} align="end" />
      </Row>
    </Column>
  );
}

function AirportName({ airport, align }: { airport: Airport | null; align: 'start' | 'end' }) {
  const colors = useColors();
  return (
    <Text
      style={{ typography: 'bodySmall', textAlign: align }}
      color={colors.onSurfaceVariant}
      maxLines={2}
      overflow="ellipsis"
      modifiers={[weight(1)]}
    >
      {airport?.shortName ?? 'Unknown'}
    </Text>
  );
}

function Airframe({ aircraft, detail }: { aircraft: Aircraft; detail: Detail | null }) {
  const client = useClient();
  const colors = useColors();
  const window = useWindowDimensions();
  const { about: photo, headers } = usePhoto(aircraft.hex);
  const { about: livery, headers: liveryHeaders } = useLivery(aircraft.hex);
  const airframe = detail?.airframe;
  const registration = airframe?.registration ?? aircraft.registration;
  const name =
    airframe?.name ?? [airframe?.manufacturer, airframe?.model].filter(Boolean).join(' ');
  if (!name && !registration && !photo && !livery) return null;
  const words = livery && liveryWords(livery);
  const width = Math.min(window.width, 640) - 32;
  return (
    <Column verticalArrangement={{ spacedBy: 12 }} modifiers={[fillMaxWidth()]}>
      <Row verticalAlignment="bottom" modifiers={[fillMaxWidth(), padding(4, 8, 4, 0)]}>
        <Text style={{ typography: 'titleLarge', fontWeight: '700' }} modifiers={[weight(1)]}>
          {name || aircraft.typeCode || 'Aircraft'}
        </Text>
        {registration ? (
          <Text style={{ typography: 'bodyLarge' }} color={colors.onSurfaceVariant}>
            {registration}
          </Text>
        ) : null}
      </Row>
      {livery && words ? (
        <RNHostView matchContents>
          <View style={[styles.livery, { width, backgroundColor: colors.surfaceContainerHigh }]}>
            <Image
              source={{ uri: client.url(livery.imageUrl), headers: liveryHeaders }}
              style={{ aspectRatio: livery.width / livery.height }}
              contentFit="contain"
              transition={250}
              accessibilityLabel={`${words.name ?? 'The aircraft'}, drawn from the side`}
            />
          </View>
        </RNHostView>
      ) : null}
      {livery && words ? (
        <Column>
          {words.name ? (
            <Text
              style={{ typography: 'titleSmall' }}
              color={colors.onSurface}
              modifiers={[padding(4, 0, 4, 0)]}
            >
              {words.name}
            </Text>
          ) : null}
          <Credit text={words.credit} url={livery.sourceUrl} />
        </Column>
      ) : null}
      {photo ? (
        <RNHostView matchContents>
          <Image
            source={{ uri: client.url(photo.imageUrl), headers }}
            style={{
              width,
              height: Math.min(width, (width * photo.height) / photo.width),
              borderRadius: 28,
            }}
            contentFit="cover"
            transition={250}
            accessibilityLabel={`Photo of ${registration ?? 'the aircraft'}`}
          />
        </RNHostView>
      ) : null}
      {photo ? (
        <Credit
          text={[`© ${photo.author ?? 'Unknown'}`, photo.license].filter(Boolean).join(' · ')}
          url={photo.sourceUrl}
        />
      ) : null}
    </Column>
  );
}

function Credit({ text, url }: { text: string; url: string | null }) {
  const colors = useColors();
  return (
    <Row
      verticalAlignment="center"
      horizontalArrangement={{ spacedBy: 4 }}
      modifiers={[
        ...(url ? [clickable(() => void Linking.openURL(url))] : []),
        padding(4, 4, 4, 4),
      ]}
    >
      <Text style={{ typography: 'bodySmall' }} color={colors.onSurfaceVariant}>
        {text}
      </Text>
      {url ? <Icon source={symbols.open} size={14} tint={colors.onSurfaceVariant} /> : null}
    </Row>
  );
}

const styles = StyleSheet.create({
  fill: { flex: 1 },
  livery: { borderRadius: 28, paddingHorizontal: 16, paddingVertical: 20 },
});
