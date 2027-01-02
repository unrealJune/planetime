import {
  BottomSheet,
  Button,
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
import { PlatformColor, StyleSheet, useColorScheme, useWindowDimensions, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import type { Aircraft, Airport, Detail } from '@/core/api';
import { emergencyOf, statusOf, subtitleOf, titleOf } from '@/core/describe';
import { altitude, speed, track } from '@/core/units';
import { useClient } from '@/data/session';
import { useSettings } from '@/data/settings';
import { serverNow, useLivery, usePhoto } from '@/data/sky';
import { sheetButton } from '@/ui/glass';
import { useTint } from '@/ui/tint';

import { FlightProfile, PROFILE_HEIGHT } from './FlightProfile';
import { Logo } from './Logo';
import type { FlightSheetProps } from './props';
import { factsOf, legsOf, liveryWords, routeNoteOf } from './rows';
import { RouteBoard, useBoardSize, useTextRoom } from './RouteBoard';
import { useProfile } from './useProfile';

const secondary = foregroundStyle({ type: 'hierarchical', style: 'secondary' });
const card = background(
  { type: 'hierarchical', style: 'quinary' },
  shapes.roundedRectangle({ cornerRadius: 22 })
);

const MARGINS = 40;
const SMALL = 179;
/** What a route adds to that, apart from its board. */
const ROUTE = 52;

/** One aircraft. Small, it is a card over the live map; pulled up, everything known about it. */
export function FlightSheet(props: FlightSheetProps) {
  const { aircraft, detail } = props;
  const accent = useTint();
  const hasRoute = detail?.flight?.origin != null || detail?.flight?.destination != null;
  const board = useBoardSize(MARGINS);
  const base = SMALL + useTextRoom(hasRoute ? 124 : 92);
  const small: PresentationDetent = { height: hasRoute ? base + ROUTE + board.height : base };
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
  const huge = useHugeText();
  const figures = (
    <>
      <Stat label="Altitude" value={altitude(a.altitude, a.onGround, units)} figure={a.altitude} />
      <Stat label="Speed" value={speed(a.speed, units)} figure={a.speed} />
      <Stat label="Track" value={track(a.track)} figure={a.track} />
    </>
  );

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

          {hasRoute ? <Route detail={detail} /> : null}

          {huge ? (
            <VStack spacing={12} modifiers={[padding({ vertical: 16, horizontal: 18 }), card]}>
              {figures}
            </VStack>
          ) : (
            <HStack spacing={0} modifiers={[padding({ vertical: 13, horizontal: 8 }), card]}>
              {figures}
            </HStack>
          )}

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

          <Climb detail={detail} />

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

/** How high it was and will be, along the way. */
function Climb({ detail }: { detail: Detail | null }) {
  const board = useBoardSize(MARGINS);
  const size = { width: board.width - 32, height: PROFILE_HEIGHT };
  const dark = useColorScheme() === 'dark';
  const profile = useProfile(detail, size, dark, dark ? '#2C2C2E' : '#FFFFFF');
  const huge = useHugeText();
  if (!profile) return null;
  const title = (
    <>
      <Text modifiers={[font({ textStyle: 'footnote' }), secondary]}>{profile.title}</Text>
      {huge ? null : <Spacer />}
      <Text modifiers={[font({ textStyle: 'footnote' }), secondary, monospacedDigit()]}>
        {profile.highest}
      </Text>
    </>
  );
  return (
    <VStack
      alignment="leading"
      spacing={10}
      modifiers={[padding({ all: 16 }), frame({ maxWidth: Infinity, alignment: 'leading' }), card]}
    >
      {huge ? (
        <VStack alignment="leading" spacing={2}>
          {title}
        </VStack>
      ) : (
        <HStack>{title}</HStack>
      )}
      <RNHostView matchContents>
        <FlightProfile picture={profile.picture} label={profile.label} size={size} />
      </RNHostView>
      {profile.note ? (
        <Text modifiers={[font({ textStyle: 'footnote' }), secondary]}>{profile.note}</Text>
      ) : null}
    </VStack>
  );
}

/** The text sizes that are for accessibility. Three things next to each other have no room at these. */
const useHugeText = () => useWindowDimensions().fontScale > 1.4;

function Stat({ label, value, figure }: { label: string; value: string; figure: number | null }) {
  const alignment = useHugeText() ? 'leading' : 'center';
  return (
    <VStack
      alignment={alignment}
      spacing={3}
      modifiers={[frame({ maxWidth: Infinity, alignment }), accessibilityElement('combine')]}
    >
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

function Route({ detail }: { detail: Detail | null }) {
  const size = useBoardSize(MARGINS);
  const huge = useHugeText();
  const names = (
    <>
      <AirportName airport={detail?.flight?.origin ?? null} side="leading" />
      <AirportName airport={detail?.flight?.destination ?? null} side="trailing" />
    </>
  );
  return (
    <VStack spacing={8}>
      <RNHostView matchContents>
        <RouteBoard detail={detail} size={size} />
      </RNHostView>
      {huge ? (
        <VStack spacing={4}>{names}</VStack>
      ) : (
        <HStack alignment="top" spacing={8}>
          {names}
        </HStack>
      )}
    </VStack>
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
