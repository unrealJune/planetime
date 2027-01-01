// Draws the map's label glyphs: signed distance fields in MapLibre's PBF format.
//
//   npm ci && node build.mjs <directory with Inter-Regular.ttf, Inter-Medium.ttf and Inter-SemiBold.ttf>
//
// The fonts are in the Inter release, https://github.com/rsms/inter/releases (extras/ttf), under the
// SIL Open Font License 1.1. The constants are the ones MapLibre expects of every glyph server.

import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import opentype from 'opentype.js';

const SIZE = 24; // pixels per em
const BUFFER = 3; // pixels round each glyph
const RADIUS = 8; // pixels the field reaches from the edge
const CUTOFF = 0.25; // the part of the range that lies inside the glyph
// MapLibre centers a line as if its font reached 26 px above the baseline. Measured from there, Inter's
// capitals are centred too; measured from Inter's own ascender (24 px) they would sit too high.
const ASCENDER = 26;
const CURVE_STEPS = 10;
const RANGES = [0, 256, 512, 768, 1024, 7680, 8192, 8448];
const FONTS = { 'Inter Regular': 'Inter-Regular.ttf', 'Inter Medium': 'Inter-Medium.ttf', 'Inter SemiBold': 'Inter-SemiBold.ttf' };

const source = process.argv[2];
if (!source) {
  console.error('usage: node build.mjs <directory with the Inter TTF files>');
  process.exit(1);
}
const target = join(dirname(fileURLToPath(import.meta.url)), '../../src/Planetime.Server/Assets/map/glyphs');

/** The outline as line segments [x1, y1, x2, y2], y upwards. */
function segments(glyph) {
  const out = [];
  let [x, y, startX, startY] = [0, 0, 0, 0];
  const line = (toX, toY) => {
    if (toX !== x || toY !== y) out.push([x, y, toX, toY]);
    [x, y] = [toX, toY];
  };
  for (const c of glyph.getPath(0, 0, SIZE).commands) {
    const [fromX, fromY] = [x, y];
    if (c.type === 'M') [x, y, startX, startY] = [c.x, -c.y, c.x, -c.y];
    else if (c.type === 'L') line(c.x, -c.y);
    else if (c.type === 'Z') line(startX, startY);
    else {
      for (let i = 1; i <= CURVE_STEPS; i++) {
        const t = i / CURVE_STEPS;
        const u = 1 - t;
        if (c.type === 'Q') line(u * u * fromX + 2 * u * t * c.x1 + t * t * c.x, u * u * fromY - 2 * u * t * c.y1 - t * t * c.y);
        else {
          line(
            u ** 3 * fromX + 3 * u * u * t * c.x1 + 3 * u * t * t * c.x2 + t ** 3 * c.x,
            u ** 3 * fromY - 3 * u * u * t * c.y1 - 3 * u * t * t * c.y2 - t ** 3 * c.y,
          );
        }
      }
    }
  }
  return out;
}

/** Distance from a point to the outline, negative inside. Overlapping contours count as one shape (non-zero winding). */
function signedDistance(lines, px, py) {
  let nearest = Infinity;
  let winding = 0;
  for (const [x1, y1, x2, y2] of lines) {
    const [dx, dy] = [x2 - x1, y2 - y1];
    const t = Math.max(0, Math.min(1, ((px - x1) * dx + (py - y1) * dy) / (dx * dx + dy * dy)));
    nearest = Math.min(nearest, (x1 + t * dx - px) ** 2 + (y1 + t * dy - py) ** 2);
    const side = dx * (py - y1) - (px - x1) * dy;
    if (y1 <= py && y2 > py && side > 0) winding++;
    else if (y1 > py && y2 <= py && side < 0) winding--;
  }
  return Math.sqrt(nearest) * (winding === 0 ? 1 : -1);
}

const varint = (value) => {
  const out = [];
  for (let n = value >>> 0; ; n >>>= 7) {
    if (n < 128) return [...out, n];
    out.push((n & 127) | 128);
  }
};
const number = (field, value) => Buffer.from([field << 3, ...varint(value)]);
const signed = (field, value) => number(field, value < 0 ? -value * 2 - 1 : value * 2);
const bytes = (field, value) => Buffer.concat([Buffer.from([(field << 3) | 2, ...varint(value.length)]), value]);

function encode(code, glyph, unitsPerEm) {
  const lines = segments(glyph);
  const advance = Math.round((glyph.advanceWidth / unitsPerEm) * SIZE);
  if (lines.length === 0) return Buffer.concat([number(1, code), number(3, 0), number(4, 0), signed(5, 0), signed(6, 0), number(7, advance)]);

  const xs = lines.flatMap((l) => [l[0], l[2]]);
  const ys = lines.flatMap((l) => [l[1], l[3]]);
  const [left, right] = [Math.floor(Math.min(...xs)), Math.ceil(Math.max(...xs))];
  const [bottom, top] = [Math.floor(Math.min(...ys)), Math.ceil(Math.max(...ys))];
  const [width, height] = [right - left, top - bottom];

  const bitmap = Buffer.alloc((width + 2 * BUFFER) * (height + 2 * BUFFER));
  let at = 0;
  for (let row = 0; row < height + 2 * BUFFER; row++) {
    for (let column = 0; column < width + 2 * BUFFER; column++) {
      const distance = signedDistance(lines, left - BUFFER + column + 0.5, top + BUFFER - row - 0.5);
      bitmap[at++] = Math.round(Math.max(0, Math.min(255, 255 - 255 * (distance / RADIUS + CUTOFF))));
    }
  }
  return Buffer.concat([
    number(1, code), bytes(2, bitmap), number(3, width), number(4, height), signed(5, left), signed(6, top - ASCENDER), number(7, advance),
  ]);
}

for (const [name, file] of Object.entries(FONTS)) {
  const data = readFileSync(join(source, file));
  const font = opentype.parse(data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength));
  mkdirSync(join(target, name), { recursive: true });
  let count = 0;
  for (const first of RANGES) {
    const range = `${first}-${first + 255}`;
    const glyphs = [];
    for (let code = first; code < first + 256; code++) {
      const index = font.charToGlyphIndex(String.fromCodePoint(code));
      if (code < 32 || (code > 126 && code < 160) || !index) continue;
      glyphs.push(bytes(3, encode(code, font.glyphs.get(index), font.unitsPerEm)));
    }
    count += glyphs.length;
    const stack = Buffer.concat([bytes(1, Buffer.from(name)), bytes(2, Buffer.from(range)), ...glyphs]);
    writeFileSync(join(target, name, `${range}.pbf`), bytes(1, stack));
  }
  console.log(`${name}: ${count} glyphs`);
}
