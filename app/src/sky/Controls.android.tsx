import {
  Box,
  Column,
  FloatingActionButton,
  Icon,
  IconButton,
  Row,
  Shape,
  Surface,
  Text,
} from '@expo/ui/jetpack-compose';
import {
  clickable,
  fillMaxHeight,
  fillMaxWidth,
  height,
  offset,
  padding,
  paddingAll,
  rotate,
  semantics,
  size,
  weight,
} from '@expo/ui/jetpack-compose/modifiers';
import { StyleSheet, View } from 'react-native';
import Animated, { useAnimatedStyle, withSpring } from 'react-native-reanimated';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { useBearing } from '@/map/bearing';
import { round } from '@/ui/round';
import { symbols } from '@/ui/symbols';
import { ThemedHost, useColors } from '@/ui/theme';

import type { ControlsProps } from './controlsProps';
import { noticeOf } from './notice';

// Material 3's expressive default spatial spring, so the button travels with the sheet.
const SPRING = { stiffness: 380, damping: 31, mass: 1 };

/** A search bar at the top with the map's options in it, and location under the thumb. */
export function Controls(props: ControlsProps) {
  const insets = useSafeAreaInsets();
  const scheme = props.dark ? 'dark' : 'light';
  const colors = useColors(scheme);
  const notice = noticeOf(props.feed, props.trouble);
  const bottom = Math.max(props.covered, insets.bottom) + 16;
  const above = useAnimatedStyle(() => ({
    transform: [{ translateY: withSpring(-bottom, SPRING) }],
  }));
  return (
    <>
      <View style={[styles.top, { top: insets.top + 8 }]} pointerEvents="box-none">
        <ThemedHost matchContents={{ vertical: true }} colorScheme={scheme} style={styles.fill}>
          <Column verticalArrangement={{ spacedBy: 8 }} horizontalAlignment="center">
            <Surface
              color={colors.surfaceContainerHigh}
              contentColor={colors.onSurfaceVariant}
              shape={Shape.Pill({})}
              shadowElevation={3}
              modifiers={[fillMaxWidth(), height(56)]}
            >
              <Row verticalAlignment="center" modifiers={[fillMaxWidth(), fillMaxHeight()]}>
                <Row
                  verticalAlignment="center"
                  horizontalArrangement={{ spacedBy: 16 }}
                  modifiers={[
                    weight(1),
                    fillMaxHeight(),
                    clickable(props.onSearch),
                    padding(20, 0, 0, 0),
                    semantics({ contentDescription: 'Search flights and airports' }),
                  ]}
                >
                  <Icon source={symbols.search} tint={colors.onSurface} size={24} />
                  <Text style={{ typography: 'bodyLarge' }} maxLines={1}>
                    Flights, aircraft, airports
                  </Text>
                </Row>
                <IconButton onClick={props.onOptions} modifiers={[padding(0, 0, 4, 0)]}>
                  <Icon source={symbols.tune} size={24} contentDescription="Map options" />
                </IconButton>
              </Row>
            </Surface>
            {notice ? (
              <Surface
                color={colors.errorContainer}
                contentColor={colors.onErrorContainer}
                shape={Shape.Pill({})}
                shadowElevation={1}
              >
                <Row
                  verticalAlignment="center"
                  horizontalArrangement={{ spacedBy: 8 }}
                  modifiers={[padding(12, 8, 16, 8)]}
                >
                  <Icon
                    source={notice.icon === 'cloud_off' ? symbols.cloudOff : symbols.warning}
                    size={18}
                  />
                  <Text style={{ typography: 'labelLarge' }}>{notice.text}</Text>
                </Row>
              </Surface>
            ) : null}
          </Column>
        </ThemedHost>
      </View>

      <Compass {...props} top={insets.top + 72} />

      <Animated.View style={[styles.locate, above]} pointerEvents="box-none">
        <ThemedHost matchContents colorScheme={scheme}>
          {/* Room for the button's shadow, which the host would cut off. */}
          <Box modifiers={[paddingAll(8)]}>
            <FloatingActionButton onClick={props.onLocate} containerColor={colors.primaryContainer}>
              <FloatingActionButton.Icon>
                <Icon
                  source={symbols.locate}
                  tint={colors.onPrimaryContainer}
                  size={24}
                  contentDescription="My location"
                />
              </FloatingActionButton.Icon>
            </FloatingActionButton>
          </Box>
        </ThemedHost>
      </Animated.View>
    </>
  );
}

/** Only when the map has been turned. */
function Compass({ dark, onNorth, top }: ControlsProps & { top: number }) {
  const scheme = dark ? 'dark' : 'light';
  const colors = useColors(scheme);
  const bearing = useBearing();
  if (bearing === 0) return null;
  return (
    <View style={[styles.compass, { top }]}>
      <ThemedHost matchContents colorScheme={scheme}>
        <Box modifiers={[paddingAll(4)]}>
          <Surface
            color={colors.surfaceContainerHigh}
            contentColor={colors.onSurface}
            shape={round(48)}
            shadowElevation={3}
            onClick={onNorth}
            modifiers={[size(48, 48), semantics({ contentDescription: 'Turn the map to north' })]}
          >
            <Box contentAlignment="center" modifiers={[size(48, 48), rotate(-bearing)]}>
              <Icon
                source={symbols.north}
                tint={colors.error}
                size={24}
                modifiers={[offset(0, -11)]}
              />
              <Text
                style={{ typography: 'titleMedium', fontWeight: '600' }}
                modifiers={[offset(0, 4)]}
              >
                N
              </Text>
            </Box>
          </Surface>
        </Box>
      </ThemedHost>
    </View>
  );
}

const styles = StyleSheet.create({
  compass: { position: 'absolute', right: 12 },
  top: { position: 'absolute', left: 16, right: 16, maxWidth: 640, marginHorizontal: 'auto' },
  locate: { position: 'absolute', right: 8, bottom: -8 },
  fill: { width: '100%' },
});
