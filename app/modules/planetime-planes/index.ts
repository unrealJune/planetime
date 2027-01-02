import { requireNativeModule } from 'expo';

import shapes from './shapes.json';

interface Native {
  set(rows: Float64Array, count: number, skew: number): void;
  look(sizes: number[], halo: number[]): void;
  attach(below: string): Promise<void>;
  detach(): Promise<void>;
}

const native = requireNativeModule<Native>('PlanetimePlanes');

/** The silhouettes there are, in the order of the atlas. */
export const SHAPES: readonly string[] = shapes;
/** Numbers for each aircraft: see `Column` in apple/shared/planes.hpp. */
export const COLUMNS = 13;

/** All aircraft there are. `skew` is the server's clock minus this one's, in milliseconds. */
export const set = (rows: Float64Array, count: number, skew: number) =>
  native.set(rows, count, skew);

/** `sizes`: zoom, size, zoom, size. `halo`: red, green, blue, alpha from 0 to 1, and how far it reaches in points. */
export const look = (sizes: number[], halo: number[]) => native.look(sizes, halo);

/** Puts the layer on the map that is on the screen, under another one. */
export const attach = (below: string) => native.attach(below);
export const detach = () => native.detach();
