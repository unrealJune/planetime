import Storage from 'expo-sqlite/kv-store';

/** Small things kept between launches. Read and written at once, so nothing waits for it. */
export const storage = {
  get: (key: string): string | null => Storage.getItemSync(key),
  set: (key: string, value: string) => Storage.setItemSync(key, value),
  remove: (key: string) => void Storage.removeItemSync(key),
};
