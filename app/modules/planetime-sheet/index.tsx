import { requireNativeView } from 'expo';
import type { ComponentType, ReactNode } from 'react';
import type { NativeSyntheticEvent } from 'react-native';

export type Detent = 'small' | 'large';

export interface StandardSheetProps {
  open: boolean;
  smallHeight: number;
  onDetentChange?: (detent: Detent) => void;
  /** Swiped away, or back was pressed at the small size. */
  onCloseRequest: () => void;
  /** It is away after `open` became false, even if it never came up. */
  onHidden: () => void;
  children: ReactNode;
}

type NativeProps = Omit<StandardSheetProps, 'onDetentChange'> & {
  onDetentChange?: (event: NativeSyntheticEvent<{ detent: Detent }>) => void;
};

const NativeSheet: ComponentType<NativeProps> = requireNativeView(
  'PlanetimeSheet',
  'StandardSheetView'
);

/** A Material 3 standard bottom sheet for Jetpack Compose content. Goes inside a full-screen Host. */
export function StandardSheet({ onDetentChange, ...props }: StandardSheetProps) {
  return (
    <NativeSheet
      {...props}
      onDetentChange={onDetentChange && ((e) => onDetentChange(e.nativeEvent.detent))}
    />
  );
}

const NativeButtons: ComponentType<{
  labels: string[];
  selected: number;
  onChoose: (event: NativeSyntheticEvent<{ index: number }>) => void;
}> = requireNativeView('PlanetimeSheet', 'ConnectedButtonsView');

/** One choice out of a few, in Material 3 Expressive's connected button group. */
export function ConnectedButtons<T extends string>({
  options,
  value,
  onChange,
}: {
  options: readonly { value: T; label: string }[];
  value: T;
  onChange: (value: T) => void;
}) {
  return (
    <NativeButtons
      labels={options.map((o) => o.label)}
      selected={options.findIndex((o) => o.value === value)}
      onChoose={(e) => onChange(options[e.nativeEvent.index]!.value)}
    />
  );
}
