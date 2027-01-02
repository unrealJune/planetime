import { storage } from './storage';

export interface View {
  center: [number, number];
  zoom: number;
}

const KEY = 'view.v1';

/** Where the map was left. Not one of the settings: it changes with every move, and no screen has to render for it. */
export const lastView = {
  get(): View | null {
    try {
      // It was among the settings once.
      return (
        JSON.parse(storage.get(KEY) ?? 'null') ??
        JSON.parse(storage.get('settings.v1') ?? '{}').view ??
        null
      );
    } catch {
      return null;
    }
  },
  set: (view: View) => storage.set(KEY, JSON.stringify(view)),
};
