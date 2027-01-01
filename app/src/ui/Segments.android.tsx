import { Column, Shape, Surface } from '@expo/ui/jetpack-compose';
import { fillMaxWidth, type ModifierConfig } from '@expo/ui/jetpack-compose/modifiers';
import { Children, type ReactNode } from 'react';

import { useColors } from './theme';

const OUTER = 20;
const INNER = 4;

/** The corners of item `index` of `count`: round where the group ends, tight where items meet. */
export function corners(index: number, count: number, across = false) {
  const first = index === 0 ? OUTER : INNER;
  const last = index === count - 1 ? OUTER : INNER;
  return Shape.RoundedCorner({
    cornerRadii: across
      ? { topStart: first, bottomStart: first, topEnd: last, bottomEnd: last }
      : { topStart: first, topEnd: first, bottomStart: last, bottomEnd: last },
  });
}

/** Material 3 Expressive's segmented list: one group of separate tiles, a hair apart. */
export function Segments({ children }: { children: ReactNode }) {
  const items = Children.toArray(children);
  return (
    <Column verticalArrangement={{ spacedBy: 2 }} modifiers={[fillMaxWidth()]}>
      {items.map((item, i) => (
        <Segment key={i} index={i} count={items.length}>
          {item}
        </Segment>
      ))}
    </Column>
  );
}

export function Segment({
  index,
  count,
  across,
  onClick,
  modifiers = [fillMaxWidth()],
  children,
}: {
  index: number;
  count: number;
  across?: boolean;
  onClick?: () => void;
  modifiers?: ModifierConfig[];
  children: ReactNode;
}) {
  const colors = useColors();
  return (
    <Surface
      color={colors.surfaceBright}
      contentColor={colors.onSurface}
      shape={corners(index, count, across)}
      onClick={onClick}
      modifiers={modifiers}
    >
      {children}
    </Surface>
  );
}
