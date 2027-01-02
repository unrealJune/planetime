import {
  BottomSheet,
  Button,
  Capsule,
  Divider,
  Group,
  Host,
  HStack,
  Image as Glyph,
  Link,
  RNHostView,
  ScrollView,
  Spacer,
  Text,
  VStack,
} from '@expo/ui/swift-ui';
import {
  accessibilityElement,
  accessibilityLabel,
  animation,
  Animation,
  background,
  contentTransition,
  font,
  foregroundStyle,
  frame,
  layoutPriority,
  lineLimit,
  minimumScaleFactor,
  monospacedDigit,
  multilineTextAlignment,
  offset,
  onGeometryChange,
  padding,
  presentationBackgroundInteraction,
  type PresentationDetent,
  presentationDetents,
  presentationDragIndicator,
  redacted,
  scrollDisabled,
  shapes,
  textSelection,
  tint,
} from '@expo/ui/swift-ui/modifiers';
import { Image } from 'expo-image';
import { useEffect, useState } from 'react';
import { PlatformColor, StyleSheet, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import type { Aircraft, Airport, Detail } from '@/core/api';
import { emergencyOf, statusOf, subtitleOf, titleOf } from '@/core/describe';
import { altitude, speed, track } from '@/core/units';
import { useClient } from '@/data/session';
import { useSettings } from '@/data/settings';
import { serverNow, useLivery, usePhoto } from '@/data/sky';
import { sheetButton } from '@/ui/glass';
import { useTint } from '@/ui/tint';

import { Logo } from './Logo';
import type { FlightSheetProps } from './props';
import { factsOf, legsOf, liveryWords, routeNoteOf } from './rows';

const secondary = foregroundStyle({ type: 'hierarchical', style: 'secondary' });
const tertiary = foregroundStyle({ type: 'hierarchical', style: 'tertiary' });
const fill = frame({ maxWidth: Infinity });
const card = background(
  { type: 'hierarchical', style: 'quinary' },
  shapes.roundedRectangle({ cornerRadius: 22 })
);

const SMALL_WITH_ROUTE = 262;
const SMALL = 179;

/** One aircraft. Small, it is a card over the live map; pulled up, everything known about it. */
export function FlightSheet(props: FlightSheetProps) {
  const { aircraft, detail } = props;
  const accent = useTint();
  const hasRoute = detail?.flight?.origin != null || detail?.flight?.destination != null;
  const small: PresentationDetent = { height: hasRoute ? SMALL_WITH_ROUTE : SMALL };
  const [large, setLarge] = useState(false);
  const { onCovered } = props;
  const insets = useSafeAreaInsets();

  useEffect(() => {
    // A detent is measured above the home indicator.
    if (props.open) onCovered(small.height + insets.bottom);
  }, [props.open, small.height, insets.bottom, onCovered]);

  return (
    <Host style={styles.host}>
      <BottomSheet
        isPresented={props.open}
        onIsPresentedChange={(presented) => {
          if (!presented && props.open) props.onClose();
        }}
        onDismiss={() => {
          setLarge(false);
          props.onGone();
        }}
      >
        <Group
          modifiers={[
            presentationDetents([small, 'large'], {
              selection: large ? 'large' : small,
              onSelectionChange: (detent) => setLarge(detent === 'large'),
            }),
            presentationBackgroundInteraction({ type: 'enabledUpThrough', detent: small }),
            presentationDragIndicator('visible'),
            tint(accent),
          ]}
        >
          {aircraft && <Content {...props} aircraft={aircraft} large={large} />}
        </Group>
      </BottomSheet>
    </Host>
  );
}

function Content({
  aircraft: a,
  detail,
  lost,
  focus,
  large,
  onRoute,
  onClose,
}: FlightSheetProps & { aircraft: Aircraft; large: boolean }) {
  const { units } = useSettings();
  const flight = detail?.flight;
  const hasRoute = flight?.origin != null || flight?.destination != null;
  const emergency = emergencyOf(a);
  const note = routeNoteOf(detail);
  const legs = legsOf(detail);

  return (
    <VStack spacing={0} modifiers={[padding({ top: 22 })]}>
      <HStack spacing={12} modifiers={[padding({ horizontal: 20 })]}>
        <Logo airline={flight?.airline ?? null} shape={a.shape} />
        <VStack
          alignment="leading"
          spacing={1}
          modifiers={[accessibilityElement('combine'), layoutPriority(1)]}
        >
          <Text modifiers={[font({ textStyle: 'title3', weight: 'bold' }), lineLimit(1)]}>
            {titleOf(a, detail)}
          </Text>
          <Text
            modifiers={[
              font({ textStyle: 'subheadline' }),
              secondary,
              lineLimit(1),
              minimumScaleFactor(0.85),
            ]}
          >
            {subtitleOf(a, detail)}
          </Text>
        </VStack>
        <Spacer minLength={0} />
        <HStack spacing={8}>
          {hasRoute ? (
            <Button
              onPress={onRoute}
              modifiers={[
                ...sheetButton,
                accessibilityLabel(focus === 'route' ? 'Follow the aircraft' : 'Show the route'),
              ]}
            >
              <Glyph
                systemName={
                  focus === 'route'
                    ? 'airplane'
                    : 'point.topleft.down.to.point.bottomright.curvepath'
                }
                modifiers={[
                  font({ size: 16, weight: 'semibold' }),
                  frame({ width: 20, height: 20 }),
                ]}
              />
            </Button>
          ) : null}
          <Button onPress={onClose} modifiers={[...sheetButton, accessibilityLabel('Close')]}>
            <Glyph
              systemName="xmark"
              modifiers={[font({ size: 16, weight: 'semibold' }), frame({ width: 20, height: 20 })]}
            />
          </Button>
        </HStack>
      </HStack>

      <ScrollView showsIndicators={large} modifiers={[scrollDisabled(!large)]}>
        <VStack spacing={16} modifiers={[padding({ horizontal: 20, top: 14, bottom: 32 })]}>
          {emergency ? (
            <HStack
              spacing={8}
              modifiers={[
                padding({ horizontal: 16, vertical: 12 }),
                frame({ maxWidth: Infinity, alignment: 'leading' }),
                foregroundStyle('#FFFFFF'),
                background('#D70015', shapes.roundedRectangle({ cornerRadius: 16 })),
              ]}
            >
              <Glyph systemName="exclamationmark.triangle.fill" modifiers={[font({ size: 16 })]} />
              <Text modifiers={[font({ textStyle: 'subheadline', weight: 'semibold' })]}>
                {emergency}
              </Text>
            </HStack>
          ) : null}

          {hasRoute ? (
            <Route
              origin={flight?.origin ?? null}
              destination={flight?.destination ?? null}
              detail={detail}
            />
          ) : null}

          <HStack spacing={0} modifiers={[padding({ vertical: 13, horizontal: 8 }), card]}>
            <Stat
              label="Altitude"
              value={altitude(a.altitude, a.onGround, units)}
              figure={a.altitude}
            />
            <Stat label="Speed" value={speed(a.speed, units)} figure={a.speed} />
            <Stat label="Track" value={track(a.track)} figure={a.track} />
          </HStack>

          <Text modifiers={[font({ textStyle: 'footnote' }), secondary]}>
            {statusOf(a, detail, lost, serverNow())}
          </Text>

          {legs.length > 0 ? (
            <HStack spacing={12} alignment="top">
              {legs.map((leg) => (
                <VStack
                  key={leg.title}
                  alignment="leading"
                  spacing={2}
                  modifiers={[
                    padding({ all: 16 }),
                    frame({ maxWidth: Infinity, alignment: 'leading' }),
                    card,
                    accessibilityElement('combine'),
                  ]}
                >
                  <Text modifiers={[font({ textStyle: 'footnote' }), secondary]}>{leg.title}</Text>
                  <Text
                    modifiers={[
                      font({ textStyle: 'title2', weight: 'semibold' }),
                      monospacedDigit(),
                    ]}
                  >
                    {leg.time}
                  </Text>
                  {leg.note ? (
                    <Text
                      modifiers={[
                        font({ textStyle: 'footnote', weight: 'medium' }),
                        foregroundStyle(leg.late ? '#D9480F' : '#1F8A4C'),
                      ]}
                    >
                      {leg.note}
                    </Text>
                  ) : null}
                </VStack>
              ))}
            </HStack>
          ) : null}

          {note ? (
            <Text
              modifiers={[
                font({ textStyle: 'footnote' }),
                secondary,
                multilineTextAlignment('center'),
              ]}
            >
              {note}
            </Text>
          ) : null}

          <Facts aircraft={a} detail={detail} />
          <Airframe aircraft={a} detail={detail} />
        </VStack>
      </ScrollView>
    </VStack>
  );
}

function Stat({ label, value, figure }: { label: string; value: string; figure: number | null }) {
  return (
    <VStack spacing={3} modifiers={[fill, accessibilityElement('combine')]}>
      <Text modifiers={[font({ textStyle: 'footnote' }), secondary]}>{label}</Text>
      <Text
        modifiers={[
          font({ textStyle: 'title3', weight: 'semibold' }),
          monospacedDigit(),
          contentTransition('numericText'),
          animation(Animation.default, figure ?? 0),
          lineLimit(1),
          minimumScaleFactor(0.7),
        ]}
      >
        {value}
      </Text>
    </VStack>
  );
}

const GLYPH = 22;

function Route({
  origin,
  destination,
  detail,
}: {
  origin: Airport | null;
  destination: Airport | null;
  detail: Detail | null;
}) {
  const [width, setWidth] = useState(0);
  const progress = detail?.progress;
  const fraction = Math.max(0, Math.min(1, progress?.fraction ?? 0.5));
  const room = Math.max(0, width - GLYPH);
  return (
    <VStack spacing={2}>
      <HStack spacing={14}>
        <Code airport={origin} />
        {/* The aircraft sits as far along the line as it is along the flight. */}
        <VStack
          modifiers={[
            fill,
            frame({ height: 30 }),
            onGeometryChange((f) => setWidth(Math.round(f.width))),
          ]}
        >
          <HStack spacing={0} modifiers={[frame({ height: 30 })]}>
            <Capsule
              modifiers={[
                foregroundStyle({ type: 'hierarchical', style: 'primary' }),
                frame({ width: room * fraction, height: 2 }),
              ]}
            />
            <Glyph
              systemName="airplane"
              modifiers={[font({ size: 17 }), frame({ width: GLYPH, height: GLYPH })]}
            />
            <Capsule
              modifiers={[
                foregroundStyle({ type: 'hierarchical', style: 'quaternary' }),
                frame({ width: room * (1 - fraction), height: 2 }),
              ]}
            />
          </HStack>
        </VStack>
        <Code airport={destination} />
      </HStack>
      <HStack alignment="top" spacing={8}>
        <AirportName airport={origin} side="leading" />
        <AirportName airport={destination} side="trailing" />
      </HStack>
    </VStack>
  );
}

function Code({ airport }: { airport: Airport | null }) {
  return (
    <Text
      modifiers={[
        font({ size: 32, weight: 'bold' }),
        ...(airport ? [accessibilityLabel(airport.name)] : [tertiary]),
      ]}
    >
      {airport ? (airport.iata ?? airport.icao) : '–––'}
    </Text>
  );
}

function AirportName({ airport, side }: { airport: Airport | null; side: 'leading' | 'trailing' }) {
  return (
    <Text
      modifiers={[
        font({ textStyle: 'footnote' }),
        secondary,
        lineLimit(2),
        multilineTextAlignment(side),
        frame({ maxWidth: Infinity, alignment: side === 'leading' ? 'topLeading' : 'topTrailing' }),
      ]}
    >
      {airport?.shortName ?? 'Unknown'}
    </Text>
  );
}

function Facts({ aircraft, detail }: { aircraft: Aircraft; detail: Detail | null }) {
  const { units } = useSettings();
  const rows = factsOf(aircraft, detail, units);
  return (
    <VStack
      spacing={0}
      modifiers={[padding({ vertical: 4 }), card, ...(detail ? [] : [redacted('placeholder')])]}
    >
      {rows.map((row, i) => (
        <VStack key={row.label} spacing={0}>
          {i > 0 ? <Divider modifiers={[padding({ leading: 18 })]} /> : null}
          <HStack
            spacing={16}
            modifiers={[padding({ horizontal: 18, vertical: 13 }), accessibilityElement('combine')]}
          >
            <Text modifiers={[font({ textStyle: 'body' }), secondary]}>{row.label}</Text>
            <Spacer />
            <Text
              modifiers={[
                font({ textStyle: 'body' }),
                monospacedDigit(),
                multilineTextAlignment('trailing'),
                ...(row.copy ? [textSelection(true)] : []),
              ]}
            >
              {row.value}
            </Text>
          </HStack>
        </VStack>
      ))}
    </VStack>
  );
}

function Airframe({ aircraft, detail }: { aircraft: Aircraft; detail: Detail | null }) {
  const client = useClient();
  const window = useWindowDimensions();
  const { about: photo, headers } = usePhoto(aircraft.hex);
  const { about: livery, headers: liveryHeaders } = useLivery(aircraft.hex);
  const airframe = detail?.airframe;
  const registration = airframe?.registration ?? aircraft.registration;
  const name =
    airframe?.name ?? [airframe?.manufacturer, airframe?.model].filter(Boolean).join(' ');
  if (!name && !registration && !photo && !livery) return null;
  const width = Math.min(window.width, 640) - 40;
  const words = livery && liveryWords(livery);
  return (
    <VStack alignment="leading" spacing={12} modifiers={[padding({ top: 8 })]}>
      <HStack alignment="firstTextBaseline" modifiers={[padding({ horizontal: 4 })]}>
        <Text modifiers={[font({ textStyle: 'title3', weight: 'bold' })]}>
          {name || aircraft.typeCode || 'Aircraft'}
        </Text>
        <Spacer />
        {registration ? (
          <Text modifiers={[font({ textStyle: 'body' }), secondary, textSelection(true)]}>
            {registration}
          </Text>
        ) : null}
      </HStack>
      {livery && words ? (
        <RNHostView matchContents>
          <View style={[styles.livery, { width }]}>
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
        <VStack alignment="leading" spacing={2}>
          {words.name ? (
            <Text
              modifiers={[
                font({ textStyle: 'subheadline', weight: 'semibold' }),
                padding({ horizontal: 4 }),
              ]}
            >
              {words.name}
            </Text>
          ) : null}
          <Credit text={words.credit} url={livery.sourceUrl} />
        </VStack>
      ) : null}
      {photo ? (
        <RNHostView matchContents>
          <Image
            source={{ uri: client.url(photo.imageUrl), headers }}
            style={{
              width,
              height: Math.min(width, (width * photo.height) / photo.width),
              borderRadius: 22,
              borderCurve: 'continuous',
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
    </VStack>
  );
}

function Credit({ text, url }: { text: string; url: string | null }) {
  const style = [font({ textStyle: 'footnote' }), secondary];
  if (!url) return <Text modifiers={[...style, padding({ horizontal: 4 })]}>{text}</Text>;
  return (
    <Link destination={url} modifiers={[padding({ horizontal: 4 })]}>
      <HStack spacing={4}>
        <Text modifiers={style}>{text}</Text>
        <Glyph
          systemName="arrow.up.right"
          modifiers={[font({ size: 10 }), secondary, offset({ y: -1 })]}
        />
      </HStack>
    </Link>
  );
}

const styles = StyleSheet.create({
  // The host only anchors the sheet: it takes no room and no touches.
  host: { position: 'absolute', width: 1, height: 1, bottom: 0, left: 0 },
  livery: {
    backgroundColor: PlatformColor('tertiarySystemFill'),
    borderRadius: 22,
    borderCurve: 'continuous',
    paddingHorizontal: 16,
    paddingVertical: 20,
  },
});
