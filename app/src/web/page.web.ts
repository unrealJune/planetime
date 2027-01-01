import './web.css';
import 'maplibre-gl/dist/maplibre-gl.css';

import { Asset } from 'expo-asset';

/* eslint-disable @typescript-eslint/no-require-imports */
const FACES: [family: string, weight: string, file: number][] = [
  ['Fira Sans', '400', require('@fontsource/fira-sans/files/fira-sans-latin-400-normal.woff2')],
  ['Fira Sans', '500', require('@fontsource/fira-sans/files/fira-sans-latin-500-normal.woff2')],
  [
    'JetBrains Mono',
    '400',
    require('@fontsource/jetbrains-mono/files/jetbrains-mono-latin-400-normal.woff2'),
  ],
  [
    'JetBrains Mono',
    '500',
    require('@fontsource/jetbrains-mono/files/jetbrains-mono-latin-500-normal.woff2'),
  ],
  ['Rajdhani', '600', require('@fontsource/rajdhani/files/rajdhani-latin-600-normal.woff2')],
];

for (const [family, weight, file] of FACES) {
  const face = new FontFace(family, `url(${Asset.fromModule(file).uri}) format('woff2')`, {
    weight,
    display: 'swap',
  });
  document.fonts.add(face);
  // Until one arrives, or if it never does, the system's font stands in.
  face.load().catch(() => {});
}
