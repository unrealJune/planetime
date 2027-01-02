import {
  AlertDialog,
  Box,
  Column,
  Icon,
  Row,
  Switch,
  Text,
  TextButton,
} from '@expo/ui/jetpack-compose';
import {
  fillMaxWidth,
  padding,
  toggleable,
  verticalScroll,
  weight,
} from '@expo/ui/jetpack-compose/modifiers';
import { type ReactNode, useState } from 'react';
import { Linking, StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { useSession } from '@/data/session';
import { settings, useSettings } from '@/data/settings';
import { Segment } from '@/ui/Segments';
import { symbols } from '@/ui/symbols';
import { ThemedHost, useColors } from '@/ui/theme';

import { ConnectedButtons, StandardSheet } from '../../modules/planetime-sheet';
import { CORRIDORS, hostOf, MAPS, type OptionsSheetProps, UNITS } from './props';

/** A standard sheet, so a change to the map shows on the map as it is made. */
export function OptionsSheet(props: OptionsSheetProps) {
  const [mounted, setMounted] = useState(false);
  if (props.open && !mounted) setMounted(true);
  if (!mounted) return null;
  return (
    <View style={StyleSheet.absoluteFill} pointerEvents="box-none">
      <ThemedHost style={styles.fill} pointerEvents="box-none">
        <StandardSheet
          open={props.open}
          smallHeight={505}
          onCloseRequest={props.onClose}
          onHidden={() => {
            setMounted(false);
            props.onGone();
          }}
        >
          <Options />
        </StandardSheet>
      </ThemedHost>
    </View>
  );
}

function Options() {
  const s = useSettings();
  const session = useSession();
  const colors = useColors();
  const insets = useSafeAreaInsets();
  const [confirming, setConfirming] = useState(false);
  if (session.state.at !== 'ready') return <Box />;
  const { client } = session.state;
  const signedIn = client.info.auth.mode === 'oidc';
  const toggles = [
    {
      title: 'Color by altitude',
      body: 'Low in warm colors, high in cool',
      value: s.altitudeColors,
      set: (altitudeColors: boolean) => settings.set({ altitudeColors }),
    },
    {
      title: 'Call signs',
      value: s.callsigns,
      set: (callsigns: boolean) => settings.set({ callsigns }),
    },
    {
      title: 'Aircraft on the ground',
      value: s.ground,
      set: (ground: boolean) => settings.set({ ground }),
    },
    ...(client.info.features.corridors
      ? [
          {
            title: 'Air corridors',
            body: CORRIDORS,
            value: s.corridors,
            set: (corridors: boolean) => settings.set({ corridors }),
          },
        ]
      : []),
  ];
  return (
    <Column
      verticalArrangement={{ spacedBy: 2 }}
      modifiers={[fillMaxWidth(), verticalScroll(), padding(16, 0, 16, insets.bottom + 24)]}
    >
      <Text
        style={{ typography: 'titleLarge', fontWeight: '700' }}
        modifiers={[padding(4, 0, 4, 12)]}
      >
        Map options
      </Text>
      <ConnectedButtons
        options={MAPS}
        value={s.mapTheme}
        onChange={(mapTheme) => settings.set({ mapTheme })}
      />
      <Box modifiers={[padding(0, 12, 0, 0)]} />
      {toggles.map((t, i) => (
        <Segment key={t.title} index={i} count={toggles.length}>
          <Line
            title={t.title}
            body={t.body}
            modifiers={[toggleable(t.value, () => t.set(!t.value), { role: 'switch' })]}
          >
            <Switch value={t.value} onCheckedChange={t.set} />
          </Line>
        </Segment>
      ))}

      <Heading>Units</Heading>
      <ConnectedButtons
        options={UNITS}
        value={s.units}
        onChange={(units) => settings.set({ units })}
      />
      <Text
        style={{ typography: 'bodySmall', textAlign: 'center' }}
        color={colors.onSurfaceVariant}
        modifiers={[fillMaxWidth(), padding(0, 4, 0, 0)]}
      >
        {UNITS.find((u) => u.value === s.units)?.example}
      </Text>

      <Heading>Server</Heading>
      <Segment index={0} count={2}>
        <Line title={hostOf(client.serverUrl)} body={signedIn ? 'Signed in' : 'Open to anyone'} />
      </Segment>
      <Segment index={1} count={2} onClick={() => setConfirming(true)}>
        <Line title={signedIn ? 'Sign out or change server' : 'Change server'} />
      </Segment>

      <Heading>Data</Heading>
      {client.info.attribution.map((a, i, all) => {
        const { url } = a;
        return (
          <Segment
            key={a.text}
            index={i}
            count={all.length}
            onClick={url ? () => void Linking.openURL(url) : undefined}
          >
            <Line title={a.text}>
              {url ? <Icon source={symbols.open} size={20} tint={colors.onSurfaceVariant} /> : null}
            </Line>
          </Segment>
        );
      })}

      {confirming ? (
        <AlertDialog onDismissRequest={() => setConfirming(false)}>
          <AlertDialog.Title>
            <Text>{signedIn ? 'Sign out?' : 'Use another server?'}</Text>
          </AlertDialog.Title>
          <AlertDialog.ConfirmButton>
            <TextButton onClick={() => (signedIn ? session.signOut() : session.changeServer())}>
              <Text>{signedIn ? 'Sign out' : 'Change server'}</Text>
            </TextButton>
          </AlertDialog.ConfirmButton>
          <AlertDialog.DismissButton>
            <Row>
              {signedIn ? (
                <TextButton onClick={() => session.changeServer()}>
                  <Text>Change server</Text>
                </TextButton>
              ) : null}
              <TextButton onClick={() => setConfirming(false)}>
                <Text>Cancel</Text>
              </TextButton>
            </Row>
          </AlertDialog.DismissButton>
        </AlertDialog>
      ) : null}
    </Column>
  );
}

function Heading({ children }: { children: string }) {
  const colors = useColors();
  return (
    <Text
      style={{ typography: 'titleSmall' }}
      color={colors.primary}
      modifiers={[padding(8, 20, 8, 8)]}
    >
      {children}
    </Text>
  );
}

function Line({
  title,
  body,
  modifiers = [],
  children,
}: {
  title: string;
  body?: string;
  modifiers?: Parameters<typeof Row>[0]['modifiers'];
  children?: ReactNode;
}) {
  const colors = useColors();
  return (
    <Row
      verticalAlignment="center"
      horizontalArrangement={{ spacedBy: 16 }}
      modifiers={[fillMaxWidth(), ...modifiers, padding(20, 14, 20, 14)]}
    >
      <Column modifiers={[weight(1)]}>
        <Text style={{ typography: 'bodyLarge' }}>{title}</Text>
        {body ? (
          <Text style={{ typography: 'bodyMedium' }} color={colors.onSurfaceVariant}>
            {body}
          </Text>
        ) : null}
      </Column>
      {children}
    </Row>
  );
}

const styles = StyleSheet.create({ fill: { flex: 1 } });
