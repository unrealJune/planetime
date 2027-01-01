import { useColorScheme } from 'react-native';

/** The app's accent on its own surfaces: the trail's mint, deepened in light mode to stay legible. */
export function useTint(): string {
  return useColorScheme() === 'dark' ? '#61FFD5' : '#00705A';
}
