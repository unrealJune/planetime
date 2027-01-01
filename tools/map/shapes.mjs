// Aircraft silhouettes, seen from above, nose up, in a 64-unit box centred on 32,32.
// Each is the right half of the outline from nose to tail; the left half is its mirror.
// Extra parts (engines, rotors) are drawn on both sides unless `single`.
const n = (v) => +v.toFixed(2);

function mirrored(half) {
  const right = half.map(([x, y]) => [32 + x, y]);
  const left = half.map(([x, y]) => [32 - x, y]).reverse();
  return 'M' + [...right, ...left].map(([x, y]) => `${n(x)} ${n(y)}`).join('L') + 'Z';
}
const both = (x, y, w, h, r) =>
  [32 + x - w / 2, 32 - x - w / 2]
    .map((l) => `<rect x="${n(l)}" y="${n(y)}" width="${w}" height="${h}" rx="${r}"/>`)
    .join('');

const body = (half, extra = '', round = 1.6) =>
  `<g fill="#fff" stroke="#fff" stroke-width="${round}" stroke-linejoin="round"><path d="${mirrored(half)}"/>${extra}</g>`;

const nose = (w, y) => [[0, y], [w * 0.45, y + 0.9], [w * 0.8, y + 3], [w, y + 6.5]];

export const shapes = {
  // Swept wings with two engines: 737, A320 and the like.
  jet: body(
    [...nose(3, 4.5), [3, 23], [26, 38.5], [26, 42], [3, 35.5], [2.4, 50], [10, 55.5], [10, 58.2], [1.2, 56], [0, 58.5]],
    both(11, 23.5, 3.4, 7, 1.7)
  ),
  // Longer, wider wing and four visible nacelles' worth of presence: 777, A350, 747.
  heavy: body(
    [...nose(3.6, 2.5), [3.6, 20.5], [29, 39], [29.4, 42.6], [3.6, 35.5], [2.8, 50.5], [12, 56.5], [12, 59.4], [1.4, 57], [0, 60]],
    both(11.5, 21.5, 4.4, 8.2, 2.1) + both(20, 29, 3.4, 6.4, 1.7)
  ),
  // Clean wing, engines on the tail, T-tail: E145, CRJ, business jets.
  regional: body(
    [...nose(2.6, 5), [2.6, 25.5], [22, 37], [22, 40], [2.6, 36], [2.4, 52], [9, 55.4], [9, 58], [0, 57.4]],
    both(5, 42, 3, 8.5, 1.5)
  ),
  // Straight wing, propeller discs: ATR, Dash 8.
  turboprop: body(
    [...nose(2.9, 6.5), [2.9, 23.5], [26, 25.6], [26, 29.6], [2.9, 32], [2.2, 49.5], [10, 51.5], [10, 55], [0, 56]],
    both(10, 19, 3.4, 11, 1.7) + both(10, 17.6, 11, 1.1, 0.55)
  ),
  // High straight wing and a single propeller: Cessna, Piper.
  light: body(
    [[0, 11], [2.2, 12], [2.8, 15], [2.8, 22], [23, 22.8], [23, 29], [2.8, 30.4], [1.5, 46], [8.5, 47], [8.5, 51], [0, 52]],
    `<rect x="24.5" y="9.4" width="15" height="1.3" rx=".65"/>`
  ),
  helicopter:
    `<g fill="#fff" stroke="#fff" stroke-width="1.6" stroke-linejoin="round"><path d="${mirrored([[0, 15], [4.2, 17.5], [5.6, 23], [5, 31], [2, 36], [1.1, 53], [6, 53.6], [6, 56], [0, 56.4]])}"/></g>` +
    `<g stroke="#fff" stroke-width="2.6" stroke-linecap="round"><path d="M14.5 9.5 49.5 44.5M49.5 9.5 14.5 44.5"/></g>`,
  glider: body(
    [[0, 15], [1.8, 17], [2.2, 24], [30, 26.6], [30, 29], [2, 30.6], [0.9, 47], [6.6, 48], [6.6, 50.6], [0, 51.4]], '', 1.2
  ),
  balloon: `<g fill="#fff"><path d="M32 8c11 0 18 8 18 18 0 9-8 16-13 21H27c-5-5-13-12-13-21C14 16 21 8 32 8Z"/><rect x="27.5" y="50" width="9" height="7" rx="2"/></g>`,
  drone:
    `<g fill="none" stroke="#fff" stroke-width="3.4" stroke-linecap="round"><path d="M21 21 43 43M43 21 21 43"/><circle cx="18" cy="18" r="7"/><circle cx="46" cy="18" r="7"/><circle cx="18" cy="46" r="7"/><circle cx="46" cy="46" r="7"/></g><rect x="26" y="26" width="12" height="12" rx="4" fill="#fff"/>`,
  vehicle: `<rect x="22" y="14" width="20" height="36" rx="7" fill="#fff"/>`,
  // No type: an arrowhead says only where it is going.
  unknown: `<path d="M32 10 50 52 32 43 14 52Z" fill="#fff" stroke="#fff" stroke-width="3" stroke-linejoin="round"/>`,
};
