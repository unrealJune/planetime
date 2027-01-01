import '@/web/page';

import { type ErrorBoundaryProps, Stack } from 'expo-router';
import * as SplashScreen from 'expo-splash-screen';
import { useEffect } from 'react';
import { GestureHandlerRootView } from 'react-native-gesture-handler';
import { SafeAreaProvider } from 'react-native-safe-area-context';

import { SessionProvider, useSession } from '@/data/session';
import { logError, startTelemetry } from '@/data/telemetry';
import { Broken } from '@/ui/Broken';

SplashScreen.preventAutoHideAsync();
startTelemetry();

/** Expo Router shows this when a screen fails to draw. */
export function ErrorBoundary({ error, retry }: ErrorBoundaryProps) {
  useEffect(() => logError(error, { where: 'screen' }), [error]);
  return <Broken retry={retry} />;
}

function Screens() {
  const { state } = useSession();
  const ready = state.at === 'ready';
  const starting = state.at === 'starting';
  useEffect(() => {
    if (!starting) SplashScreen.hideAsync();
  }, [starting]);
  if (starting) return null;
  return (
    <Stack screenOptions={{ headerShown: false, animation: 'fade' }}>
      <Stack.Protected guard={ready}>
        <Stack.Screen name="index" />
      </Stack.Protected>
      <Stack.Protected guard={!ready}>
        <Stack.Screen name="welcome" />
      </Stack.Protected>
    </Stack>
  );
}

export default function RootLayout() {
  return (
    <GestureHandlerRootView style={{ flex: 1 }}>
      <SafeAreaProvider>
        <SessionProvider>
          <Screens />
        </SessionProvider>
      </SafeAreaProvider>
    </GestureHandlerRootView>
  );
}
