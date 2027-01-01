import { Pressable, StyleSheet, Text, View } from 'react-native';

/** When a screen fails to draw. It uses nothing of the app's own, since that is what may have failed. */
export function Broken({ retry }: { retry: () => void }) {
  return (
    <View style={styles.page}>
      <Text role="heading" style={styles.title}>
        Something went wrong
      </Text>
      <Text style={styles.text}>Planetime ran into a problem and had to stop.</Text>
      <Pressable role="button" onPress={retry} style={styles.button}>
        <Text style={styles.label}>Start again</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  page: {
    flex: 1,
    alignItems: 'center',
    justifyContent: 'center',
    gap: 12,
    padding: 32,
    backgroundColor: '#0a161e',
  },
  title: { color: '#f4f6f5', fontSize: 22, fontWeight: '600' },
  text: { color: '#b9c4c9', fontSize: 16, textAlign: 'center' },
  button: {
    minHeight: 48,
    marginTop: 12,
    paddingHorizontal: 28,
    justifyContent: 'center',
    borderRadius: 24,
    backgroundColor: '#b3dbd2',
  },
  label: { color: '#0d0d0d', fontSize: 16, fontWeight: '600' },
});
