import type { Bounds } from './geo';

/**
 * What the map shows at this moment. It changes with every frame of a pan, so it lives outside the screen's state:
 * whoever draws aircraft reads it when it is time to draw, and nothing else has to render again.
 */
export class Look {
  bounds: Bounds | null = null;
  /** Somebody has their fingers on the map. */
  held = false;
  private listeners = new Set<() => void>();

  constructor(
    public zoom: number,
    public lat: number
  ) {}

  hold() {
    this.held = true;
  }

  /** The map is on its way. */
  pass(bounds: Bounds) {
    this.bounds = bounds;
  }

  /** The map came to rest somewhere. */
  settle(zoom: number, lat: number, bounds: Bounds) {
    Object.assign(this, { zoom, lat, bounds, held: false });
    this.listeners.forEach((listener) => listener());
  }

  watch(listener: () => void) {
    this.listeners.add(listener);
    return () => void this.listeners.delete(listener);
  }
}
