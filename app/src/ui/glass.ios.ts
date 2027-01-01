import {
  background,
  buttonBorderShape,
  buttonStyle,
  controlSize,
  glassEffect,
  shapes,
} from '@expo/ui/swift-ui/modifiers';
import { isLiquidGlassAvailable } from 'expo-glass-effect';

/** iOS 26 and later draw Liquid Glass; before that, the system's material stands in for it. */
export const GLASS = isLiquidGlassAvailable();

/** A round icon button floating over the map. */
export const roundGlass = GLASS
  ? [glassEffect({ glass: { variant: 'regular', interactive: true }, shape: 'circle' })]
  : [background({ type: 'material', material: 'regular' }, shapes.circle())];

export const capsuleGlass = GLASS
  ? [glassEffect({ glass: { variant: 'regular', interactive: true }, shape: 'capsule' })]
  : [background({ type: 'material', material: 'regular' }, shapes.capsule())];

/** A round icon button inside a sheet. */
export const sheetButton = [
  buttonStyle(GLASS ? 'glass' : 'bordered'),
  buttonBorderShape('circle'),
  controlSize('large'),
];
