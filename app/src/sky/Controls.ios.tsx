import { Button, GlassEffectContainer, Host, HStack, Image, Text, VStack } from '@expo/ui/swift-ui';
import {
  accessibilityLabel,
  buttonStyle,
  contentShape,
  font,
  foregroundStyle,
  frame,
  padding,
  rotationEffect,
  shapes,
} from '@expo/ui/swift-ui/modifiers';
import type { SFSymbol } from 'sf-symbols-typescript';
import { StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { useBearing } from '@/map/bearing';
import { capsuleGlass, roundGlass } from '@/ui/glass';

import type { ControlsProps } from './controlsProps';
import { noticeOf } from './notice';

const SIZE = 48;

function Round({ icon, label, onPress }: { icon: SFSymbol; label: string; onPress: () => void }) {
  return (
    <Button onPress={onPress} modifiers={[buttonStyle('plain'), accessibilityLabel(label)]}>
      <Image
        systemName={icon}
        modifiers={[
          font({ size: 19, weight: 'medium' }),
          foregroundStyle({ type: 'hierarchical', style: 'primary' }),
          frame({ width: SIZE, height: SIZE }),
          contentShape(shapes.circle()),
          ...roundGlass,
        ]}
      />
    </Button>
  );
}

/** Only when the map has been turned. */
function Compass({ onPress }: { onPress: () => void }) {
  const bearing = useBearing();
  if (bearing === 0) return null;
  return (
    <Button
      onPress={onPress}
      modifiers={[buttonStyle('plain'), accessibilityLabel('Turn the map to north')]}
    >
      <VStack
        spacing={0}
        modifiers={[
          rotationEffect(-bearing),
          frame({ width: SIZE, height: SIZE }),
          contentShape(shapes.circle()),
          ...roundGlass,
        ]}
      >
        <Image
          systemName="arrowtriangle.up.fill"
          modifiers={[font({ size: 9 }), foregroundStyle('#FF453A')]}
        />
        <Text
          modifiers={[
            font({ size: 15, weight: 'semibold' }),
            foregroundStyle({ type: 'hierarchical', style: 'primary' }),
          ]}
        >
          N
        </Text>
      </VStack>
    </Button>
  );
}

/** What floats over the map: options and location as in any map, and search within thumb's reach. */
export function Controls(props: ControlsProps) {
  const insets = useSafeAreaInsets();
  const scheme = props.dark ? 'dark' : 'light';
  const notice = noticeOf(props.feed, props.trouble);
  return (
    <>
      <View style={[styles.side, { top: insets.top + 8 }]} pointerEvents="box-none">
        <Host matchContents colorScheme={scheme}>
          <GlassEffectContainer spacing={4}>
            <VStack spacing={10}>
              <Round icon="slider.horizontal.3" label="Map options" onPress={props.onOptions} />
              <Round icon="location.fill" label="My location" onPress={props.onLocate} />
              {props.search === 'button' ? (
                <Round icon="magnifyingglass" label="Search" onPress={props.onSearch} />
              ) : null}
              <Compass onPress={props.onNorth} />
            </VStack>
          </GlassEffectContainer>
        </Host>
      </View>

      {notice && (
        <View style={[styles.notice, { top: insets.top + 8 }]} pointerEvents="none">
          <Host matchContents colorScheme={scheme}>
            <HStack
              spacing={6}
              modifiers={[padding({ horizontal: 14 }), frame({ height: 36 }), ...capsuleGlass]}
            >
              <Image systemName={notice.symbol} modifiers={[font({ textStyle: 'footnote' })]} />
              <Text modifiers={[font({ textStyle: 'footnote', weight: 'medium' })]}>
                {notice.text}
              </Text>
            </HStack>
          </Host>
        </View>
      )}

      {props.search === 'bar' && (
        <View style={[styles.search, { bottom: Math.max(insets.bottom, 16) }]}>
          <Host matchContents={{ vertical: true }} colorScheme={scheme} style={styles.fill}>
            <Button
              onPress={props.onSearch}
              modifiers={[buttonStyle('plain'), accessibilityLabel('Search flights and airports')]}
            >
              <HStack
                spacing={8}
                modifiers={[
                  padding({ horizontal: 18 }),
                  frame({ maxWidth: Infinity, alignment: 'leading' }),
                  frame({ height: 52 }),
                  contentShape(shapes.capsule()),
                  ...capsuleGlass,
                ]}
              >
                <Image
                  systemName="magnifyingglass"
                  modifiers={[font({ textStyle: 'body', weight: 'medium' })]}
                />
                <Text
                  modifiers={[
                    font({ textStyle: 'body' }),
                    foregroundStyle({ type: 'hierarchical', style: 'secondary' }),
                  ]}
                >
                  Flights, aircraft, airports
                </Text>
              </HStack>
            </Button>
          </Host>
        </View>
      )}
    </>
  );
}

const styles = StyleSheet.create({
  side: { position: 'absolute', right: 16 },
  notice: { position: 'absolute', alignSelf: 'center' },
  search: { position: 'absolute', left: 20, right: 20, maxWidth: 480, marginHorizontal: 'auto' },
  fill: { width: '100%' },
});
