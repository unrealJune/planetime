// Draws the app icon in the Shoreline design language: an aircraft over the water, on the night
// flip-dot board. `bun run icon [folder]`.
//   planetime.icon   iOS 26+ (Icon Composer layers)
//   icon.png         iOS before 26, stores, and the web
//   android-*.png    adaptive icon layers and the themed icon
//   splash.png
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import sharp from 'sharp';

const out = process.argv[2] ?? new URL('../../app/assets/', import.meta.url).pathname;
rmSync(`${out}/planetime.icon`, { recursive: true, force: true });
mkdirSync(`${out}/planetime.icon/Assets`, { recursive: true });

// The board is 23 dots each way, 0,0 at the top left. Rows from TOP down.
const BOARD = 23;
const TOP = 3;
const PLANE = [
  '..###..................',
  '...###.................',
  '...####................',
  '...####................',
  '...###############.....',
  '...#################...',
  '.....##############....',
  '.........####..........',
  '........####...........',
  '........###............',
  '.......###.............',
];
const FACE = '#0D0D0D';
const UNLIT = '#191919';
const RAMP = ['#66A6D9', '#80BFE6', '#94D1E0', '#A6DED1', '#BFE8D9', '#E0F0E8', '#F2F6F2'];
const [FOAM, SHALLOW, DEEP] = ['#80B8AE', '#468287', '#28586A'];
const SIZE = 1024;

const dot = (x, y, color) =>
  `<rect x="${x + 0.13}" y="${y + 0.13}" width="0.74" height="0.74" rx="0.15" fill="${color}"/>`;

/** `across`: how many dots fit across the picture, with the board in the middle. */
const svg = (inner, across = BOARD) => {
  const pitch = SIZE / across;
  const edge = (SIZE - BOARD * pitch) / 2;
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${SIZE}" height="${SIZE}" viewBox="0 0 ${SIZE} ${SIZE}"><g transform="translate(${edge} ${edge}) scale(${pitch})">${inner}</g></svg>`;
};

/** The top of the water in one column. */
const shore = (x) => Math.round(16.6 + 1.1 * Math.sin(x * 0.62));

/** Dots run past the board on every side, for shapes that show more than the middle. */
const SPILL = 8;
const field = (color) => {
  let dots = '';
  for (let y = -SPILL; y < BOARD + SPILL; y++) {
    for (let x = -SPILL; x < BOARD + SPILL; x++) {
      const c = color(x, y - shore(x));
      if (c) dots += dot(x, y, c);
    }
  }
  return dots;
};
const unlit = field((_, depth) => (depth < 0 ? UNLIT : null));
const water = field((_, depth) =>
  depth < 0 ? null : depth === 0 ? FOAM : depth < 3 ? SHALLOW : DEEP
);

const lit = PLANE.flatMap((row, y) => [...row].flatMap((c, x) => (c === '#' ? [[x, y + TOP]] : [])));
const left = Math.min(...lit.map(([x]) => x));
const right = Math.max(...lit.map(([x]) => x));
const plane = (one) =>
  lit
    .map(([x, y]) => {
      const sweep = (0.88 * (x - left)) / (right - left) + (0.12 * y) / BOARD;
      return dot(x, y, one ?? RAMP[Math.round(sweep * 6)]);
    })
    .join('');
const face = `<rect x="-20" y="-20" width="70" height="70" fill="${FACE}"/>`;

// Android shows the middle 72 of 108 and masks it, often to a circle: more board, and the aircraft one
// dot in, so the tail stays inside.
const ANDROID = 35;
const inset = (inner) => `<g transform="translate(1 1)">${inner}</g>`;

const layer = (name, glass, shadow) => ({
  layers: [{ 'image-name': `${name}.svg`, name, glass }],
  name,
  shadow: shadow ? { kind: 'neutral', opacity: 0.5 } : { kind: 'none', opacity: 0 },
  translucency: { enabled: false, value: 0 },
});
const write = (name, text) => writeFileSync(`${out}/planetime.icon/${name}`, text);
write('Assets/plane.svg', svg(plane()));
write('Assets/water.svg', svg(water));
write('Assets/board.svg', svg(unlit));
write(
  'icon.json',
  `${JSON.stringify(
    {
      fill: { solid: 'srgb:0.05098,0.05098,0.05098,1.00000' },
      groups: [layer('plane', true, true), layer('water', true, false), layer('board', false, false)],
      'supported-platforms': { circles: ['watchOS'], squares: 'shared' },
    },
    null,
    2
  )}\n`
);

const png = (markup, file) => sharp(Buffer.from(markup)).png().toFile(`${out}/${file}`);
await Promise.all([
  png(svg(face + unlit + water + plane()), 'icon.png'),
  png(svg(face + unlit + water, ANDROID), 'android-background.png'),
  png(svg(inset(plane()), ANDROID), 'android-foreground.png'),
  png(
    svg(inset(plane('#FFFFFF')) + field((_, d) => (d === 0 ? '#FFFFFF' : null)), ANDROID),
    'android-monochrome.png'
  ),
  png(svg(plane()), 'splash.png'),
]);
