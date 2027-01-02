import { Image } from 'expo-image';

/** The curve alone. What goes with it is native text around it. */
export function FlightProfile({
  picture,
  label,
  size,
}: {
  picture: string;
  label: string;
  size: { width: number; height: number };
}) {
  return (
    <Image
      source={{ uri: picture }}
      style={size}
      accessible
      accessibilityRole="image"
      accessibilityLabel={label}
    />
  );
}

export const PROFILE_HEIGHT = 92;
