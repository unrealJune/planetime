// Draws the map's sprite sheets: aircraft as signed distance fields (so the style can color them
// and keep a halo), plus the callsign pill, airport dot and road shields as plain images.
import fs from 'node:fs';
import path from 'node:path';
import sharp from 'sharp';
import { shapes } from './shapes.mjs';

const OUT = path.resolve(import.meta.dirname, '../../server/src/Planetime.Server/Assets/map/sprites');
const SIZE = 38; // the largest aircraft, in map pixels
const PAD = 4; // room for the halo
const RADIUS = 8, CUTOFF = 0.25; // the constants MapLibre decodes SDF icons with
const OVER = 8;

const INF = 1e20;
/** Felzenszwalb's exact squared distance transform, one line at a time. */
function edt1d(f, n, d, v, z) {
  let k = 0; v[0] = 0; z[0] = -INF; z[1] = INF;
  for (let q = 1; q < n; q++) {
    let s;
    do { const r = v[k]; s = (f[q] - f[r] + q * q - r * r) / (q - r) / 2; } while (s <= z[k] && --k > -1);
    k++; v[k] = q; z[k] = s; z[k + 1] = INF;
  }
  for (let q = 0, k2 = 0; q < n; q++) { while (z[k2 + 1] < q) k2++; const r = v[k2]; d[q] = (q - r) * (q - r) + f[r]; }
}
function edt(grid, n) {
  const f = new Float64Array(n), d = new Float64Array(n), v = new Int32Array(n), z = new Float64Array(n + 1);
  for (let x = 0; x < n; x++) { for (let y = 0; y < n; y++) f[y] = grid[y * n + x]; edt1d(f, n, d, v, z); for (let y = 0; y < n; y++) grid[y * n + x] = d[y]; }
  for (let y = 0; y < n; y++) { for (let x = 0; x < n; x++) f[x] = grid[y * n + x]; edt1d(f, n, d, v, z); for (let x = 0; x < n; x++) grid[y * n + x] = d[x]; }
  return grid;
}

/** How far every pixel of a square is from the outline of an aircraft, in pixels: outside is positive. */
async function distances(svgBody, px) {
  const big = px * OVER, view = (64 * (SIZE + PAD * 2)) / SIZE, off = (view - 64) / 2;
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${big}" height="${big}" viewBox="${-off} ${-off} ${view} ${view}">${svgBody}</svg>`;
  const raw = await sharp(Buffer.from(svg)).ensureAlpha().extractChannel('alpha').raw().toBuffer();
  const outside = new Float64Array(big * big), inside = new Float64Array(big * big);
  for (let i = 0; i < raw.length; i++) { const on = raw[i] > 127; outside[i] = on ? 0 : INF; inside[i] = on ? INF : 0; }
  edt(outside, big); edt(inside, big);
  return Float64Array.from({ length: px * px }, (_, k) => {
    const i = Math.floor((Math.floor(k / px) + 0.5) * OVER) * big + Math.floor(((k % px) + 0.5) * OVER);
    return (Math.sqrt(outside[i]) - Math.sqrt(inside[i])) / OVER;
  });
}
const byte = (v) => Math.round(Math.max(0, Math.min(255, v)));

async function sdf(svgBody, ratio) {
  const px = (SIZE + PAD * 2) * ratio, out = Buffer.alloc(px * px * 4);
  (await distances(svgBody, px)).forEach((d, i) => out.set([255, 255, 255, byte(255 - 255 * (d / RADIUS + CUTOFF))], i * 4));
  return { w: px, h: px, buf: out, meta: { sdf: true } };
}

/** The same aircraft for the apps, which draw them themselves: one column of squares, a byte for each pixel. */
async function atlas() {
  const CELL = 72, REACH = 4, perPixel = (SIZE + PAD * 2) / CELL, names = Object.keys(shapes);
  const cells = [];
  for (const name of names)
    cells.push(Buffer.from((await distances(shapes[name], CELL)).map((d) => byte(127.5 - (127.5 * d * perPixel) / REACH))));
  const text = Buffer.concat(cells).toString('base64').match(/.{1,120}/g).map((line) => `    "${line}"`).join('\n');
  const to = path.resolve(import.meta.dirname, '../../app/modules/planetime-planes');
  fs.writeFileSync(path.join(to, 'apple/shared/atlas.h'), `// Written by tools/map/build-sprites.mjs. Distances to the outline, ${REACH} points to either side of it.
#pragma once

namespace planetime::atlas {
constexpr int CELL = ${CELL};
constexpr int COUNT = ${names.length};
/// How much of the map a square covers, in points, when an aircraft is drawn at size 1.
constexpr float POINTS = ${SIZE + PAD * 2};
constexpr float REACH = ${REACH};
constexpr char BASE64[] =
${text};
} // namespace planetime::atlas
`);
  fs.writeFileSync(path.join(to, 'shapes.json'), JSON.stringify(names, null, 2) + '\n');
  console.log(`atlas: ${names.length} aircraft, ${CELL}×${CELL * names.length}`);
}

async function image(w, h, body, ratio, meta = {}) {
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${w * ratio}" height="${h * ratio}" viewBox="0 0 ${w} ${h}">${body}</svg>`;
  const buf = await sharp(Buffer.from(svg)).ensureAlpha().raw().toBuffer();
  const scale = (v) => v.map((a) => (Array.isArray(a) ? a.map((b) => b * ratio) : a * ratio));
  return { w: w * ratio, h: h * ratio, buf, meta: Object.fromEntries(Object.entries(meta).map(([k, v]) => [k, scale(v)])) };
}

const pill = (fill) => [26, 24, `<rect x="0" y="0" width="26" height="24" rx="8" fill="${fill}"/>`,
  { stretchX: [[9, 17]], stretchY: [[9, 15]], content: [7, 3.5, 19, 20.5] }];
const shield = (body) => (w) => [w, 18, body(w)];
const interstate = shield((w) => {
  const c = w / 2;
  const side = (k) => (x) => +(c + k * (x - c)).toFixed(2); // k = -1 mirrors, so both sides match
  const [r, l] = [side(1), side(-1)];
  return `<path d="M${c} 2.2C${r(c + 3)} 2.9 ${r(w - 5)} 2.4 ${r(w - 3.2)} .9C${r(w)} 5 ${r(w - 0.2)} 11.5 ${r(w - 5)} 14C${r(w - 8)} 15.5 ${r(c + 2)} 16 ${c} 17.3C${l(c + 2)} 16 ${l(w - 8)} 15.5 ${l(w - 5)} 14C${l(w - 0.2)} 11.5 ${l(w)} 5 ${l(w - 3.2)} .9C${l(w - 5)} 2.4 ${l(c + 3)} 2.9 ${c} 2.2Z" fill="#3a5680" stroke="#93a7bc" stroke-width=".9"/>`;
});
const highway = shield((w) => `<rect x=".6" y=".6" width="${w - 1.2}" height="16.800" rx="5" fill="#5b6a72" stroke="#98a6ad" stroke-width=".9"/>`);

async function sheet(ratio) {
  const items = [];
  for (const [name, body] of Object.entries(shapes)) items.push([`plane-${name}`, await sdf(body, ratio)]);
  items.push(['pill-dark', await image(...pill('#61ffd5').slice(0, 3), ratio, pill('')[3])]);
  items.push(['pill-light', await image(...pill('#00705a').slice(0, 3), ratio, pill('')[3])]);
  items.push(['airport-dark', await image(12, 12, '<circle cx="6" cy="6" r="3.600" fill="#16242f" stroke="#9fb4c2" stroke-width="1.600"/>', ratio)]);
  items.push(['airport-light', await image(12, 12, '<circle cx="6" cy="6" r="3.600" fill="#fff" stroke="#5d6f7c" stroke-width="1.600"/>', ratio)]);
  for (const len of [1, 2, 3, 4]) {
    const w = 14 + len * 4;
    items.push([`interstate-${len}`, await image(...interstate(w), ratio)]);
    items.push([`highway-${len}`, await image(...highway(w), ratio)]);
  }
  const WIDTH = 256 * ratio; let x = 0, y = 0, row = 0; const json = {};
  for (const [name, im] of items) {
    if (x + im.w > WIDTH) { x = 0; y += row + 1; row = 0; }
    json[name] = { x, y, width: im.w, height: im.h, pixelRatio: ratio, ...im.meta };
    im.x = x; im.y = y; x += im.w + 1; row = Math.max(row, im.h);
  }
  const suffix = ratio === 1 ? '' : `@${ratio}x`;
  await sharp({ create: { width: WIDTH, height: y + row, channels: 4, background: { r: 0, g: 0, b: 0, alpha: 0 } } })
    .composite(items.map(([, im]) => ({ input: im.buf, raw: { width: im.w, height: im.h, channels: 4 }, left: im.x, top: im.y })))
    .png({ compressionLevel: 9 }).toFile(path.join(OUT, `planetime${suffix}.png`));
  fs.writeFileSync(path.join(OUT, `planetime${suffix}.json`), JSON.stringify(json, null, 1));
  console.log(`planetime${suffix}: ${items.length} images, ${WIDTH}×${y + row}`);
}
fs.mkdirSync(OUT, { recursive: true });
for (const r of [1, 2, 3]) await sheet(r);
await atlas();

// A contact sheet to look at while drawing, large and as on a map: `node build-sprites.mjs --preview out.png`.
const at = process.argv.indexOf('--preview');
if (at > 0) {
  const [cell, across] = [150, 8], names = Object.keys(shapes), rows = Math.ceil(names.length / across);
  const all = (size, step, top) => names.map((k, i) => `<svg x="${(i % across) * step + 15}" y="${top + Math.floor(i / across) * step + 8}" width="${size}" height="${size}" viewBox="0 0 64 64">${shapes[k]}</svg>`).join('');
  const label = names.map((k, i) => `<text x="${(i % across) * cell + 70}" y="${Math.floor(i / across) * cell + 144}" font-size="13" font-family="sans-serif" fill="#9fb4c2" text-anchor="middle">${k}</text>`).join('');
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${cell * across}" height="${rows * cell + rows * 60 + 20}"><rect width="100%" height="100%" fill="#243648"/>${all(124, cell, 0)}${label}${all(SIZE, 60, rows * cell + 10)}<g transform="translate(560 0)">${all(SIZE * 0.62, 44, rows * cell + 20)}</g></svg>`;
  await sharp(Buffer.from(svg)).png().toFile(process.argv[at + 1]);
}
