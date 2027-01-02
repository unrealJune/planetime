import {
  Button,
  Host,
  HStack,
  ProgressView,
  Text,
  TextField,
  useNativeState,
  VStack,
} from '@expo/ui/swift-ui';
import {
  autocorrectionDisabled,
  background,
  buttonBorderShape,
  buttonStyle,
  controlSize,
  disabled,
  font,
  foregroundStyle,
  frame,
  keyboardType,
  multilineTextAlignment,
  onSubmit,
  padding,
  shapes,
  submitLabel,
  textInputAutocapitalization,
  tint,
} from '@expo/ui/swift-ui/modifiers';
import { StatusBar } from 'expo-status-bar';
import { KeyboardAvoidingView, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { GLASS } from '@/ui/glass';

import { Backdrop, Mark } from './Backdrop';
import { useWelcome } from './useWelcome';

const secondary = foregroundStyle({ type: 'hierarchical', style: 'secondary' });

export function WelcomeScreen() {
  const insets = useSafeAreaInsets();
  const w = useWelcome();
  const text = useNativeState(w.address);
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
          style={{ width: '100%', marginBottom: insets.bottom + 12 }}
        >
          <VStack spacing={22} modifiers={[padding({ horizontal: 28 }), tint('#61FFD5')]}>
            <VStack spacing={8}>
              <Text modifiers={[font({ textStyle: 'largeTitle', weight: 'bold' })]}>Planetime</Text>
              <Text
                modifiers={[
                  font({ textStyle: 'body' }),
                  secondary,
                  multilineTextAlignment('center'),
                ]}
              >
                {signingIn
                  ? `Your server asks you to sign in with ${w.provider ?? 'your account'}.`
                  : 'Every aircraft overhead, live. Enter your server to begin.'}
              </Text>
            </VStack>

            {signingIn ? null : (
              <TextField
                text={text}
                placeholder="planetime.example.com"
                onTextChange={w.setAddress}
                modifiers={[
                  keyboardType('url'),
                  textInputAutocapitalization('never'),
                  autocorrectionDisabled(),
                  submitLabel('go'),
                  onSubmit(() => w.connect(text.get())),
                  font({ textStyle: 'body' }),
                  padding({ horizontal: 20, vertical: 16 }),
                  background({ type: 'material', material: 'ultraThin' }, shapes.capsule()),
                ]}
              />
            )}

            {w.error ? (
              <Text
                modifiers={[
                  font({ textStyle: 'footnote' }),
                  foregroundStyle('#FFB4A8'),
                  multilineTextAlignment('center'),
                ]}
              >
                {w.error}
              </Text>
            ) : null}

            <VStack spacing={6}>
              <Button
                onPress={signingIn ? w.signIn : () => w.connect(text.get())}
                modifiers={[
                  buttonStyle(GLASS ? 'glassProminent' : 'borderedProminent'),
                  buttonBorderShape('capsule'),
                  controlSize('extraLarge'),
                  disabled(w.busy),
                ]}
              >
                <HStack spacing={8} modifiers={[frame({ maxWidth: Infinity })]}>
                  {w.busy ? <ProgressView modifiers={[controlSize('small')]} /> : null}
                  <Text modifiers={[font({ textStyle: 'headline' }), foregroundStyle('#06251D')]}>
                    {signingIn ? 'Sign in' : 'Continue'}
                  </Text>
                </HStack>
              </Button>
              {signingIn ? (
                <Button
                  label="Use another server"
                  onPress={w.back}
                  modifiers={[buttonStyle('borderless'), controlSize('large')]}
                />
              ) : null}
            </VStack>
          </VStack>
        </Host>
      </KeyboardAvoidingView>
    </View>
  );
}

const styles = StyleSheet.create({
  fill: { flex: 1 },
});
