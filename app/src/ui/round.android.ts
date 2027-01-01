import { Shape } from '@expo/ui/jetpack-compose';

/** A circle `across` dp wide. Expo UI's own circle draws nothing unless it is told its radius in pixels. */
export const round = (across: number) => {
  const r = across / 2;
  return Shape.RoundedCorner({
    cornerRadii: { topStart: r, topEnd: r, bottomStart: r, bottomEnd: r },
  });
};
