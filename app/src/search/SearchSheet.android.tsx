import {
  BackHandler,
  BasicTextField,
  type BasicTextFieldRef,
  Box,
  Column,
  Icon,
  IconButton,
  LazyColumn,
  LinearWavyProgressIndicator,
  Row,
  Shape,
  Surface,
  Text,
  useNativeState,
} from '@expo/ui/jetpack-compose';
import {
  fillMaxHeight,
  fillMaxSize,
  fillMaxWidth,
  height,
  imePadding,
  padding,
  scrollDismissesKeyboard,
  size,
  weight,
} from '@expo/ui/jetpack-compose/modifiers';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet } from 'react-native';
import Animated, { FadeIn, FadeOut } from 'react-native-reanimated';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { altitude } from '@/core/units';
import { useSettings } from '@/data/settings';
import { Segment } from '@/ui/Segments';
import { round } from '@/ui/round';
import { symbols } from '@/ui/symbols';
import { ThemedHost, useColors } from '@/ui/theme';

import { placeOf, type SearchSheetProps } from './props';
import { useSearch } from './useSearch';

/** Material's full-screen search view, opened from the search bar. */
export function SearchSheet(props: SearchSheetProps) {
  const { open, onGone } = props;
  const wasOpen = useRef(false);
  useEffect(() => {
    if (wasOpen.current && !open) onGone();
    wasOpen.current = open;
  }, [open, onGone]);
  if (!open) return null;
  return (
    <Animated.View
      entering={FadeIn.duration(200)}
      exiting={FadeOut.duration(150)}
      style={StyleSheet.absoluteFill}
    >
      <ThemedHost style={styles.fill}>
        <SearchView {...props} />
      </ThemedHost>
    </Animated.View>
  );
}

interface Item {
  key: string;
  icon: number;
  title: string;
  subtitle: string | null;
  value: string;
  onClick: () => void;
}

function SearchView({ onAircraft, onAirport, onClose }: SearchSheetProps) {
  const field = useRef<BasicTextFieldRef>(null);
  /** The keyboard outlives the field it was for unless the field lets go of it first. */
  const leave = (then: () => void) => () => {
    field.current?.blur();
    then();
  };
  const colors = useColors();
  const insets = useSafeAreaInsets();
  const { units } = useSettings();
  const text = useNativeState('');
  const [query, setQuery] = useState('');
  const search = useSearch(query);
  const results = 'results' in search ? search.results : null;
  const groups: { title: string; items: Item[] }[] = [
    {
      title: 'Aircraft',
      items: (results?.aircraft ?? []).map(({ aircraft, title, subtitle }) => ({
        key: aircraft.hex,
        icon: symbols.flight,
        title,
        subtitle,
        value: altitude(aircraft.altitude, aircraft.onGround, units),
        onClick: leave(() => onAircraft(aircraft)),
      })),
    },
    {
      title: 'Airports',
      items: (results?.airports ?? []).map((airport) => ({
        key: airport.icao,
        icon: symbols.place,
        title: airport.shortName,
        subtitle: placeOf(airport),
        value: airport.iata ?? airport.icao,
        onClick: leave(() => onAirport(airport)),
      })),
    },
  ];

  return (
    <Surface
      color={colors.surfaceContainer}
      contentColor={colors.onSurface}
      modifiers={[fillMaxSize()]}
    >
      <BackHandler onBack={leave(onClose)} />
      <Column modifiers={[fillMaxSize(), imePadding(), padding(0, insets.top + 8, 0, 0)]}>
        <Surface
          color={colors.surfaceBright}
          contentColor={colors.onSurface}
          shape={Shape.Pill({})}
          modifiers={[fillMaxWidth(), padding(16, 0, 16, 0), height(56)]}
        >
          <Row verticalAlignment="center" modifiers={[fillMaxWidth(), fillMaxHeight()]}>
            <IconButton onClick={leave(onClose)} modifiers={[padding(4, 0, 4, 0)]}>
              <Icon source={symbols.back} size={24} contentDescription="Back" />
            </IconButton>
            <BasicTextField
              ref={field}
              value={text}
              autoFocus
              singleLine
              cursorColor={colors.primary}
              textStyle={{ color: colors.onSurface, fontSize: 16 }}
              keyboardOptions={{
                capitalization: 'characters',
                autoCorrectEnabled: false,
                imeAction: 'search',
              }}
              onValueChange={setQuery}
              modifiers={[weight(1)]}
            >
              <BasicTextField.Placeholder>
                <Text style={{ typography: 'bodyLarge' }} color={colors.onSurfaceVariant}>
                  Flights, aircraft, airports
                </Text>
              </BasicTextField.Placeholder>
            </BasicTextField>
            {query ? (
              <IconButton
                onClick={() => {
                  text.set('');
                  setQuery('');
                }}
                modifiers={[padding(0, 0, 4, 0)]}
              >
                <Icon source={symbols.close} size={24} contentDescription="Clear" />
              </IconButton>
            ) : (
              <Box modifiers={[size(16, 16)]} />
            )}
          </Row>
        </Surface>
        {search.at === 'searching' ? (
          <LinearWavyProgressIndicator modifiers={[fillMaxWidth(), padding(32, 8, 32, 0)]} />
        ) : null}

        {results ? (
          <LazyColumn
            verticalArrangement={{ spacedBy: 2 }}
            contentPadding={{ start: 16, end: 16, top: 8, bottom: insets.bottom + 16 }}
            modifiers={[fillMaxWidth(), weight(1), scrollDismissesKeyboard()]}
          >
            {groups.flatMap(({ title, items }) =>
              items.length === 0
                ? []
                : [
                    <Text
                      key={title}
                      style={{ typography: 'titleSmall' }}
                      color={colors.primary}
                      modifiers={[padding(8, 16, 8, 8)]}
                    >
                      {title}
                    </Text>,
                    ...items.map((item, i) => (
                      <Segment key={item.key} index={i} count={items.length} onClick={item.onClick}>
                        <Result item={item} />
                      </Segment>
                    )),
                  ]
            )}
          </LazyColumn>
        ) : (
          <Hint
            {...(search.at === 'nothing'
              ? {
                  title: `No results for “${query.trim()}”`,
                  body: 'Only aircraft in the air now can be found. Check the flight number, or try an airport.',
                }
              : search.at === 'failed'
                ? {
                    title: 'Can’t search right now',
                    body: 'The server didn’t answer. Check your connection and try again.',
                  }
                : {
                    title: 'Find a flight',
                    body: 'Try a flight number like DL2824, a registration like N3764D, or an airport.',
                  })}
          />
        )}
      </Column>
    </Surface>
  );
}

function Result({ item }: { item: Item }) {
  const colors = useColors();
  return (
    <Row
      verticalAlignment="center"
      horizontalArrangement={{ spacedBy: 16 }}
      modifiers={[fillMaxWidth(), padding(16, 12, 20, 12)]}
    >
      <Surface
        color={colors.secondaryContainer}
        contentColor={colors.onSecondaryContainer}
        shape={round(40)}
        modifiers={[size(40, 40)]}
      >
        <Box contentAlignment="center" modifiers={[size(40, 40)]}>
          <Icon source={item.icon} size={20} />
        </Box>
      </Surface>
      <Column modifiers={[weight(1)]}>
        <Text style={{ typography: 'titleMedium' }} maxLines={1} overflow="ellipsis">
          {item.title}
        </Text>
        {item.subtitle ? (
          <Text
            style={{ typography: 'bodyMedium' }}
            color={colors.onSurfaceVariant}
            maxLines={1}
            overflow="ellipsis"
          >
            {item.subtitle}
          </Text>
        ) : null}
      </Column>
      <Text style={{ typography: 'labelLarge' }} color={colors.onSurfaceVariant}>
        {item.value}
      </Text>
    </Row>
  );
}

function Hint({ title, body }: { title: string; body: string }) {
  const colors = useColors();
  return (
    <Column
      horizontalAlignment="center"
      verticalArrangement={{ spacedBy: 8 }}
      modifiers={[fillMaxWidth(), padding(40, 96, 40, 0)]}
    >
      <Text style={{ typography: 'headlineSmall', textAlign: 'center' }}>{title}</Text>
      <Text
        style={{ typography: 'bodyLarge', textAlign: 'center' }}
        color={colors.onSurfaceVariant}
      >
        {body}
      </Text>
    </Column>
  );
}

const styles = StyleSheet.create({ fill: { flex: 1 } });
