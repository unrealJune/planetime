import {
  Button,
  Column,
  Host,
  LoadingIndicator,
  OutlinedTextField,
  Shape,
  Text,
  TextButton,
  useMaterialColors,
  useNativeState,
} from '@expo/ui/jetpack-compose';
import { fillMaxWidth, height, padding, size } from '@expo/ui/jetpack-compose/modifiers';
import { StatusBar } from 'expo-status-bar';
import { KeyboardAvoidingView, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Backdrop, Mark } from './Backdrop';
import { useWelcome } from './useWelcome';

// The one screen in our own colors and not the wallpaper's.
const SEED = '#80B8AE';

export function WelcomeScreen() {
  const insets = useSafeAreaInsets();
  const w = useWelcome();
  const text = useNativeState(w.address);
  const colors = useMaterialColors({ colorScheme: 'dark', seedColor: SEED });
  const signingIn = w.step === 'sign-in';
  return (
    <View style={styles.fill}>
      <StatusBar style="light" />
      <Backdrop />
      <KeyboardAvoidingView behavior="padding" style={styles.fill}>
        <Mark />
        <Host
          matchContents={{ vertical: true }}
          colorScheme="dark"
          seedColor={SEED}
          style={{ width: '100%', marginBottom: insets.bottom + 16 }}
        >
          <Column
            horizontalAlignment="center"
            verticalArrangement={{ spacedBy: 12 }}
            modifiers={[fillMaxWidth(), padding(24, 0, 24, 0)]}
          >
            <Text style={{ typography: 'displaySmall', fontWeight: '700' }}>Planetime</Text>
            <Text
              style={{ typography: 'bodyLarge', textAlign: 'center' }}
              color={colors.onSurfaceVariant}
              modifiers={[padding(0, 0, 0, 12)]}
            >
              {signingIn
                ? `Your server asks you to sign in with ${w.provider ?? 'your account'}.`
                : 'Every aircraft overhead, live. Enter your server to begin.'}
            </Text>
            {signingIn ? null : (
              <OutlinedTextField
                value={text}
                singleLine
                isError={w.error != null}
                shape={Shape.Pill({})}
                keyboardOptions={{
                  keyboardType: 'uri',
                  autoCorrectEnabled: false,
                  capitalization: 'none',
                  imeAction: 'go',
                }}
                keyboardActions={{ onGo: () => w.connect(text.get()) }}
                onValueChange={w.setAddress}
                modifiers={[fillMaxWidth()]}
              >
                <OutlinedTextField.Placeholder>
                  <Text>planetime.example.com</Text>
                </OutlinedTextField.Placeholder>
              </OutlinedTextField>
            )}
            {w.error ? (
              <Text style={{ typography: 'bodyMedium', textAlign: 'center' }} color={colors.error}>
                {w.error}
              </Text>
            ) : null}
            <Button
              onClick={signingIn ? w.signIn : () => w.connect(text.get())}
              enabled={!w.busy}
              modifiers={[fillMaxWidth(), height(56)]}
            >
              {w.busy ? (
                <LoadingIndicator modifiers={[size(32, 32)]} />
              ) : (
                <Text style={{ typography: 'titleMedium' }}>
                  {signingIn ? 'Sign in' : 'Continue'}
                </Text>
              )}
            </Button>
            {signingIn ? (
              <TextButton onClick={w.back}>
                <Text>Use another server</Text>
              </TextButton>
            ) : null}
          </Column>
        </Host>
      </KeyboardAvoidingView>
    </View>
  );
}

const styles = StyleSheet.create({
  fill: { flex: 1 },
});
