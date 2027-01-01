import { createModifierWithEventListener } from '@expo/ui/swift-ui/modifiers';
import { requireNativeModule } from 'expo';

// The module registers the modifier when it is created, and it is created when it is first asked for.
requireNativeModule('PlanetimeSearch');

/** A search field in the navigation bar that opens ready to type in. */
export const activeSearch = (prompt: string, onChange: (text: string) => void) =>
  createModifierWithEventListener(
    'activeSearch',
    (event: { text?: string }) => onChange(event?.text ?? ''),
    { prompt }
  );
