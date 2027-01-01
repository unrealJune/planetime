import { Image } from 'expo-image';
import { StyleSheet, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

/** Shoreline's ocean ground. */
export function Backdrop() {
  return (
    <View
      style={[
        StyleSheet.absoluteFill,
        { experimental_backgroundImage: 'linear-gradient(to bottom, #112E3F, #0A161E 60%)' },
      ]}
    />
  );
}

/** The icon's aircraft, in the room that is left above the form. It gets smaller to let the keyboard in. */
export function Mark() {
  const { top } = useSafeAreaInsets();
  return (
    <View style={[styles.room, { paddingTop: top + 12 }]}>
      <Image
        source={require('../../assets/splash.png')}
        style={styles.art}
        contentFit="contain"
        accessible={false}
      />
    </View>
  );
}

const styles = StyleSheet.create({
  room: { flex: 1, alignItems: 'center', justifyContent: 'center', paddingBottom: 12 },
  art: { width: 300, height: '100%', maxHeight: 300 },
});
