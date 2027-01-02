import { Stack } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import { Platform } from 'react-native';

/** The color of the clock and its neighbors. On an iPhone the screen decides that, and doesn't listen to anybody else. */
export function TopBar({ style }: { style: 'light' | 'dark' }) {
  if (Platform.OS === 'ios') return <Stack.Screen options={{ statusBarStyle: style }} />;
  return <StatusBar style={style} />;
}
