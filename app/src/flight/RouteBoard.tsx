import { Image } from 'expo-image';
import { useEffect, useMemo } from 'react';
import { StyleSheet, useColorScheme, useWindowDimensions, View } from 'react-native';
import Animated, {
  Easing,
  useAnimatedStyle,
  useReducedMotion,
  useSharedValue,
  withTiming,
} from 'react-native-reanimated';

import type { Detail } from '@/core/api';
import { boardSvg, PAINT, routeBoard, sizeOf } from '@/core/flipdot';

import { useBoard } from './useBoard';

const SWEEP_MS = 700;
const { width: WIDTH, height: HEIGHT } = sizeOf(routeBoard('', '', 0));

/** As wide as the sheet has room for, up to where its dots would look like tiles. */
export function useBoardSize(margins: number) {
  const window = useWindowDimensions();
  const width = Math.min(window.width - margins, 460);
  return { width, height: Math.round((width * HEIGHT) / WIDTH) };
}

/** How much higher the small sheet has to be for larger text, when `lines` is the height of its lines at the usual size. */
export function useTextRoom(lines: number) {
  const { fontScale, height } = useWindowDimensions();
  return Math.round(Math.min(Math.max(0, fontScale - 1) * lines, height * 0.2));
}

const picture = (svg: string) => ({ uri: `data:image/svg+xml;base64,${btoa(svg)}` });

/**
 * The flight on a flip-dot board. Two pictures, made when the flight or its place along the way changes: the dark
 * board, and the lit dots that are swept in over it when it first appears.
 */
export function RouteBoard({
  detail,
  size,
}: {
  detail: Detail | null;
  size: { width: number; height: number };
}) {
  const paint = PAINT[useColorScheme() === 'dark' ? 'shore' : 'paper'];
  const { board, label } = useBoard(detail);
  const face = useMemo(() => picture(boardSvg(board, paint, 'face')), [board, paint]);
  const lit = useMemo(() => picture(boardSvg(board, paint, 'lit')), [board, paint]);
  const still = useReducedMotion();
  const swept = useSharedValue(still ? 1 : 0);
  useEffect(() => {
    swept.value = withTiming(1, { duration: SWEEP_MS, easing: Easing.out(Easing.quad) });
  }, [swept]);
  const sweep = useAnimatedStyle(() => ({ width: swept.value * size.width }));
  return (
    <View
      style={[styles.board, size, { backgroundColor: paint.face }]}
      accessible
      accessibilityRole="image"
      accessibilityLabel={label}
    >
      <Image source={face} style={size} />
      <Animated.View style={[styles.lit, { height: size.height }, sweep]}>
        <Image source={lit} style={size} />
      </Animated.View>
    </View>
  );
}

const styles = StyleSheet.create({
  board: { borderRadius: 14, borderCurve: 'continuous', overflow: 'hidden' },
  lit: { position: 'absolute', left: 0, top: 0, overflow: 'hidden' },
});
