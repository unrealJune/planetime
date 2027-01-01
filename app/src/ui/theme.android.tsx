import {
  Host,
  type HostProps,
  isDynamicColorAvailable,
  useMaterialColors,
} from '@expo/ui/jetpack-compose';
import type { ColorSchemeName } from 'react-native';

/** The wallpaper's colors where Android has them (12 and up), and a scheme from our own teal below. */
const SEED = isDynamicColorAvailable ? undefined : '#00705A';

export const useColors = (colorScheme?: ColorSchemeName) =>
  useMaterialColors({ colorScheme, seedColor: SEED });

export function ThemedHost(props: HostProps) {
  return <Host seedColor={SEED} {...props} />;
}
