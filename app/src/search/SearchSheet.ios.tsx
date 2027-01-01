import {
  BottomSheet,
  Button,
  ContentUnavailableView,
  Group,
  Host,
  HStack,
  Image as Glyph,
  List,
  NavigationStack,
  Section,
  Spacer,
  Text,
  Toolbar,
  ToolbarItem,
  VStack,
} from '@expo/ui/swift-ui';
import {
  accessibilityElement,
  autocorrectionDisabled,
  background,
  contentShape,
  font,
  foregroundStyle,
  frame,
  lineLimit,
  listStyle,
  navigationBarTitleDisplayMode,
  navigationTitle,
  presentationDetents,
  presentationDragIndicator,
  shapes,
  textInputAutocapitalization,
  tint,
} from '@expo/ui/swift-ui/modifiers';
import { useState } from 'react';
import { StyleSheet } from 'react-native';
import type { SFSymbol } from 'sf-symbols-typescript';

import { altitude } from '@/core/units';
import { useSettings } from '@/data/settings';
import { useTint } from '@/ui/tint';

import { activeSearch } from '../../modules/planetime-search';
import { placeOf, type SearchSheetProps } from './props';
import { useSearch } from './useSearch';

export function SearchSheet(props: SearchSheetProps) {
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
            presentationDetents(['large']),
            presentationDragIndicator('visible'),
            tint(accent),
          ]}
        >
          <Results {...props} />
        </Group>
      </BottomSheet>
    </Host>
  );
}

function Results({ onAircraft, onAirport, onClose }: SearchSheetProps) {
  const { units } = useSettings();
  const [query, setQuery] = useState('');
  const search = useSearch(query);
  const results = 'results' in search ? search.results : null;

  return (
    <NavigationStack>
      <Toolbar
        modifiers={[
          navigationTitle('Search'),
          navigationBarTitleDisplayMode('inline'),
          activeSearch('Flights, aircraft, airports', setQuery),
          textInputAutocapitalization('characters'),
          autocorrectionDisabled(),
        ]}
      >
        {results ? (
          <List modifiers={[listStyle('insetGrouped')]}>
            {results.aircraft.length > 0 ? (
              <Section title="Aircraft">
                {results.aircraft.map(({ aircraft, title, subtitle }) => (
                  <Row
                    key={aircraft.hex}
                    icon="airplane"
                    title={title}
                    subtitle={subtitle}
                    value={altitude(aircraft.altitude, aircraft.onGround, units)}
                    onPress={() => onAircraft(aircraft)}
                  />
                ))}
              </Section>
            ) : null}
            {results.airports.length > 0 ? (
              <Section title="Airports">
                {results.airports.map((airport) => (
                  <Row
                    key={airport.icao}
                    icon="mappin"
                    title={airport.shortName}
                    subtitle={placeOf(airport)}
                    value={airport.iata ?? airport.icao}
                    onPress={() => onAirport(airport)}
                  />
                ))}
              </Section>
            ) : null}
          </List>
        ) : search.at === 'nothing' ? (
          <ContentUnavailableView
            title={`No results for “${query.trim()}”`}
            systemImage="magnifyingglass"
            description="Only aircraft in the air now can be found. Check the flight number, or try an airport."
          />
        ) : search.at === 'failed' ? (
          <ContentUnavailableView
            title="Can’t search right now"
            systemImage="wifi.slash"
            description="The server didn’t answer. Check your connection and try again."
          />
        ) : (
          <ContentUnavailableView
            title="Find a flight"
            systemImage="airplane"
            description="Try a flight number like DL2824, a registration like N3764D, or an airport."
          />
        )}
        <Toolbar.Content>
          <ToolbarItem placement="cancellationAction">
            <Button role="close" label="Close" systemImage="xmark" onPress={onClose} />
          </ToolbarItem>
        </Toolbar.Content>
      </Toolbar>
    </NavigationStack>
  );
}

function Row({
  icon,
  title,
  subtitle,
  value,
  onPress,
}: {
  icon: SFSymbol;
  title: string;
  subtitle: string | null;
  value: string;
  onPress: () => void;
}) {
  // By name: inside a button, the hierarchical styles are shades of the button's own tint.
  return (
    <Button onPress={onPress}>
      <HStack
        spacing={12}
        modifiers={[
          foregroundStyle('primary'),
          contentShape(shapes.rectangle()),
          accessibilityElement('combine'),
        ]}
      >
        <Glyph
          systemName={icon}
          modifiers={[
            font({ size: 14, weight: 'semibold' }),
            foregroundStyle('secondary'),
            frame({ width: 32, height: 32 }),
            background('#78788029', shapes.circle()),
          ]}
        />
        <VStack alignment="leading" spacing={1}>
          <Text modifiers={[font({ textStyle: 'body', weight: 'medium' }), lineLimit(1)]}>
            {title}
          </Text>
          {subtitle ? (
            <Text
              modifiers={[
                font({ textStyle: 'subheadline' }),
                foregroundStyle('secondary'),
                lineLimit(1),
              ]}
            >
              {subtitle}
            </Text>
          ) : null}
        </VStack>
        <Spacer />
        <Text modifiers={[font({ textStyle: 'body' }), foregroundStyle('secondary')]}>{value}</Text>
      </HStack>
    </Button>
  );
}

const styles = StyleSheet.create({
  host: { position: 'absolute', width: 1, height: 1, bottom: 0, left: 0 },
});
