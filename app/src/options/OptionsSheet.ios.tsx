import {
  BottomSheet,
  Button,
  ConfirmationDialog,
  Form,
  Group,
  Host,
  LabeledContent,
  Link,
  NavigationStack,
  Picker,
  Section,
  Text,
  Toggle,
  Toolbar,
  ToolbarItem,
} from '@expo/ui/swift-ui';
import {
  font,
  foregroundStyle,
  navigationBarTitleDisplayMode,
  navigationTitle,
  pickerStyle,
  presentationBackgroundInteraction,
  presentationDetents,
  presentationDragIndicator,
  tag,
  tint,
} from '@expo/ui/swift-ui/modifiers';
import { useState } from 'react';
import { StyleSheet } from 'react-native';

import { useSession } from '@/data/session';
import { settings, type Settings, useSettings } from '@/data/settings';
import { useTint } from '@/ui/tint';

import { CORRIDORS, hostOf, MAPS, type OptionsSheetProps, UNITS } from './props';

/** Half height first, with the map live behind it: a change to the map shows as it is made. */
export function OptionsSheet(props: OptionsSheetProps) {
  const accent = useTint();
  return (
    <Host style={styles.host}>
      <BottomSheet
        isPresented={props.open}
        onIsPresentedChange={(presented) => {
          if (!presented && props.open) props.onClose();
        }}
        onDismiss={props.onGone}
      >
        <Group
          modifiers={[
            presentationDetents(['medium', 'large']),
            presentationBackgroundInteraction({ type: 'enabledUpThrough', detent: 'medium' }),
            presentationDragIndicator('visible'),
            tint(accent),
          ]}
        >
          <Options onClose={props.onClose} />
        </Group>
      </BottomSheet>
    </Host>
  );
}

function Options({ onClose }: { onClose: () => void }) {
  const s = useSettings();
  const session = useSession();
  const [confirming, setConfirming] = useState(false);
  if (session.state.at !== 'ready') return null;
  const { client } = session.state;
  const signedIn = client.info.auth.mode === 'oidc';
  const { corridors } = client.info.features;
  return (
    <NavigationStack>
      <Toolbar
        modifiers={[navigationTitle('Map options'), navigationBarTitleDisplayMode('inline')]}
      >
        <Form>
          <Section title="Map">
            <Picker
              label="Appearance"
              selection={s.mapTheme}
              onSelectionChange={(mapTheme: Settings['mapTheme']) => settings.set({ mapTheme })}
              modifiers={[pickerStyle('segmented')]}
            >
              {MAPS.map((m) => (
                <Text key={m.value} modifiers={[tag(m.value)]}>
                  {m.label}
                </Text>
              ))}
            </Picker>
          </Section>
          <Section
            footer={
              <Text>
                {'Low aircraft are drawn in warm colors and high ones in cool colors.' +
                  (corridors ? ` Corridors are ${CORRIDORS.toLowerCase()}.` : '')}
              </Text>
            }
          >
            <Toggle
              label="Color by altitude"
              isOn={s.altitudeColors}
              onIsOnChange={(altitudeColors) => settings.set({ altitudeColors })}
            />
            <Toggle
              label="Call signs"
              isOn={s.callsigns}
              onIsOnChange={(callsigns) => settings.set({ callsigns })}
            />
            <Toggle
              label="Aircraft on the ground"
              isOn={s.ground}
              onIsOnChange={(ground) => settings.set({ ground })}
            />
            {corridors && (
              <Toggle
                label="Air corridors"
                isOn={s.corridors}
                onIsOnChange={(corridors) => settings.set({ corridors })}
              />
            )}
          </Section>
          <Section>
            <Picker
              label="Units"
              selection={s.units}
              onSelectionChange={(units: Settings['units']) => settings.set({ units })}
              modifiers={[pickerStyle('menu')]}
            >
              {UNITS.map((u) => (
                <Text key={u.value} modifiers={[tag(u.value)]}>
                  {`${u.label} (${u.example})`}
                </Text>
              ))}
            </Picker>
          </Section>
          <Section title="Server">
            <LabeledContent label="Address">
              <Text>{hostOf(client.serverUrl)}</Text>
            </LabeledContent>
            <ConfirmationDialog
              title={signedIn ? 'Sign out?' : 'Use another server?'}
              isPresented={confirming}
              onIsPresentedChange={setConfirming}
              titleVisibility="visible"
            >
              <ConfirmationDialog.Trigger>
                <Button
                  role={signedIn ? 'destructive' : 'default'}
                  label={signedIn ? 'Sign out' : 'Change server'}
                  onPress={() => setConfirming(true)}
                />
              </ConfirmationDialog.Trigger>
              <ConfirmationDialog.Actions>
                {signedIn ? (
                  <Button role="destructive" label="Sign out" onPress={() => session.signOut()} />
                ) : null}
                <Button label="Change server" onPress={() => session.changeServer()} />
                <Button role="cancel" label="Cancel" />
              </ConfirmationDialog.Actions>
            </ConfirmationDialog>
          </Section>
          <Section title="Data">
            {client.info.attribution.map((a) =>
              a.url ? (
                <Link key={a.text} destination={a.url} label={a.text} />
              ) : (
                <Text
                  key={a.text}
                  modifiers={[
                    font({ textStyle: 'body' }),
                    foregroundStyle({ type: 'hierarchical', style: 'secondary' }),
                  ]}
                >
                  {a.text}
                </Text>
              )
            )}
          </Section>
        </Form>
        <Toolbar.Content>
          <ToolbarItem placement="confirmationAction">
            <Button role="close" label="Done" systemImage="checkmark" onPress={onClose} />
          </ToolbarItem>
        </Toolbar.Content>
      </Toolbar>
    </NavigationStack>
  );
}

const styles = StyleSheet.create({
  host: { position: 'absolute', width: 1, height: 1, bottom: 0, left: 0 },
});
