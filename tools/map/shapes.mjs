// Aircraft silhouettes, seen from above, nose up, in a 64-unit box centered on 32,32.
// Most are built from the measurements of a real one, in meters, so that they differ in what really differs: size, sweep,
// where the engines are and how many.
const n = (v) => +v.toFixed(2);

/**
 * How large one is drawn, for its real size. In true proportion a Cessna next to an A380 would be a dot, so the differences
 * are smaller than they are: twice the size is drawn about 1.4 times as large. An A380 fills the box.
 */
const LARGEST = 80, FULL = 62, SQUEEZE = 0.48;
const scaleOf = (meters) => (FULL * (meters / LARGEST) ** SQUEEZE) / meters;

const mirrored = (half) =>
  'M' + [...half.map(([x, y]) => [32 + x, y]), ...half.map(([x, y]) => [32 - x, y]).reverse()].map(([x, y]) => `${n(x)} ${n(y)}`).join('L') + 'Z';
const shape = (half) => `<path d="${mirrored(half)}"/>`;
const pair = (x, y, w, h) =>
  [32 + x, 32 - x].map((c) => `<rect x="${n(c - w / 2)}" y="${n(y)}" width="${n(w)}" height="${n(h)}" rx="${n(w / 2)}"/>`).join('');
const one = (y, w, h) => `<rect x="${n(32 - w / 2)}" y="${n(y)}" width="${n(w)}" height="${n(h)}" rx="${n(w / 2)}"/>`;
/** Smaller about its middle, for the ones that are drawn by hand. */
const sized = (part, k) => `<g transform="translate(${n(32 - 32 * k)} ${n(32 - 32 * k)}) scale(${k})">${part}</g>`;
const filled = (parts, round = 1.2) => `<g fill="#fff" stroke="#fff" stroke-width="${round}" stroke-linejoin="round">${parts}</g>`;

/**
 * @param length, span, width  of the whole and of the fuselage, in meters
 * @param wing   at: where its front edge leaves the fuselage, as a part of the length. root, tip: how deep it is there.
 *               sweep: how far back the tip's front edge is, as a part of half the span. rake: a swept-back end to it.
 * @param tail   span, root, tip, sweep as for the wing. at: where it begins.
 * @param under  engines on the wing: how far out, as a part of half the span, and how wide and long
 * @param rear   engines on the fuselage: where, how wide and long, and whether there is one in the middle
 * @param props  propellers, as engines on the wing with a disc in front of them
 */
function plane({ length, span, width, wing, tail, under = [], rear, props = [], nacelle = 1.5, spinner = 0, behind = 0.8, fat = 1.12, size }) {
  const k = scaleOf(size ?? Math.max(length, span)), top = 32 - (length * k) / 2;
  const at = (x, y) => [x * k, top + y * k];
  const [half, r] = [span / 2, (width * fat) / 2];
  const back = wing.at * length;
  const edge = (x) => back + x * wing.sweep; // the front edge of the wing at this distance from the middle
  const deep = (x) => wing.root + (wing.tip - wing.root) * (x / half);

  const nose = [[0, 0], [r * 0.5, r * 0.45], [r * 0.85, r * 1.3], [r, r * 2.6]];
  const fuselage = [...nose, [r, length * 0.68], [r * 0.72, length * 0.84], [r * 0.3, length * 0.97], [0, length]];

  const end = wing.rake ? half * (1 - wing.rake) : half;
  const wings = [[0, back - r * 0.5], [r, back], [end, edge(end)]];
  if (wing.rake) wings.push([half, edge(half) + half * wing.rake * 0.75], [half, edge(half) + half * wing.rake * 0.75 + 0.3]);
  wings.push([end, edge(end) + wing.tip]);
  // The rear edge is straight across near the fuselage, and bends where the engines are.
  const bend = wing.bend ?? 0.36;
  wings.push([half * bend, Math.max(edge(half * bend) + deep(half * bend), back + wing.root * 0.94)], [0, back + wing.root]);

  const h = tail.span / 2, from = tail.at * length;
  const tails = [[0, from - r * 0.3], [h, from + h * tail.sweep], [h, from + h * tail.sweep + tail.tip], [0, from + tail.root]];

  let parts = [fuselage, wings, tails].map((half_) => shape(half_.map(([x, y]) => at(x, y)))).join('');
  const engine = (x, y, w, l) => { const [cx, cy] = at(x, y); return pair(cx, cy, w * k, l * k); };
  for (const [out, w, l] of under) parts += engine(half * out, edge(half * out) - l * 0.8, w * 1.15, l * 1.1);
  if (rear) {
    parts += engine(r + (rear.width * fat) / 2 - 0.1, rear.at * length, rear.width * fat, rear.long);
    if (rear.middle) { const [, y] = at(0, rear.at * length + rear.long * 0.5); parts += one(y, rear.width * fat * k, rear.long * k); }
  }
  for (const [out, disc, l] of props) {
    const y = edge(half * out) - l * 0.7;
    parts += engine(half * out, y, nacelle * fat, l + behind);
    const [cx, cy] = at(half * out, y - 0.3);
    parts += [32 + cx, 32 - cx].map((c) => `<rect x="${n(c - (disc * k) / 2)}" y="${n(cy)}" width="${n(disc * k)}" height="1" rx=".5"/>`).join('');
  }
  if (spinner) parts += `<rect x="${n(32 - (spinner * k) / 2)}" y="${n(top - 0.8)}" width="${n(spinner * k)}" height="1" rx=".5"/>`;
  return filled(parts);
}

/** What airliners have in common. */
const swept = { at: 0.34, sweep: 0.5 };

export const shapes = {
  // Single aisle: 737, A320, 757. Also an airliner of an unknown type.
  jet: plane({ length: 38.5, span: 35.8, width: 3.9, wing: { ...swept, root: 7.6, tip: 1.6 }, tail: { at: 0.84, span: 13.4, root: 4.2, tip: 1.5, sweep: 0.62 }, under: [[0.31, 2.3, 4.6]] }),
  // A size smaller, with its engines under the wing, too: Embraer E-Jets, A220.
  smalljet: plane({ length: 32.5, span: 29.5, width: 3.1, wing: { ...swept, at: 0.37, root: 5.6, tip: 1.3 }, tail: { at: 0.84, span: 11, root: 3.4, tip: 1.2, sweep: 0.6 }, under: [[0.3, 1.9, 3.8]] }),
  // Two aisles and two engines: A330, 767, A300. Also a heavy one of an unknown type.
  heavy: plane({ length: 60, span: 58.5, width: 5.5, wing: { ...swept, sweep: 0.56, root: 11.5, tip: 2.4 }, tail: { at: 0.84, span: 19.4, root: 6.6, tip: 2.3, sweep: 0.66 }, under: [[0.32, 3.4, 6.6]] }),
  // Thin wings that are swept back once more at their ends: 787, A350.
  b787: plane({ length: 62.5, span: 62, width: 5.7, wing: { ...swept, at: 0.35, sweep: 0.58, root: 11, tip: 2.6, rake: 0.17 }, tail: { at: 0.85, span: 19.8, root: 6.4, tip: 2, sweep: 0.72 }, under: [[0.32, 3.7, 6]] }),
  // The longest, with the largest engines there are.
  b777: plane({ length: 73.9, span: 64.8, width: 6.2, wing: { ...swept, at: 0.36, sweep: 0.6, root: 13, tip: 2.6, rake: 0.08 }, tail: { at: 0.86, span: 21.5, root: 7.4, tip: 2.4, sweep: 0.68 }, under: [[0.31, 4.5, 7.6]] }),
  // Four engines and a wide, far swept wing.
  b747: plane({ length: 70.7, span: 64.4, width: 6.8, wing: { ...swept, at: 0.29, sweep: 0.74, root: 15, tip: 3.2 }, tail: { at: 0.84, span: 22.2, root: 8, tip: 2.6, sweep: 0.76 }, under: [[0.36, 3, 6.4], [0.66, 3, 6]] }),
  // The same on two full decks: shorter for its width, with by far the largest wing.
  a380: plane({ length: 72.7, span: 79.8, width: 7.8, wing: { ...swept, at: 0.3, sweep: 0.64, root: 20, tip: 3.8 }, tail: { at: 0.83, span: 30.4, root: 10.5, tip: 3.4, sweep: 0.72 }, under: [[0.34, 3.6, 7], [0.63, 3.6, 6.6]] }),
  // Four engines on a slim one: A340, DC-8, KC-135.
  a340: plane({ length: 66, span: 58, width: 5.4, wing: { ...swept, at: 0.36, sweep: 0.56, root: 10.5, tip: 2.4 }, tail: { at: 0.86, span: 19.4, root: 6.2, tip: 2.2, sweep: 0.66 }, under: [[0.32, 2.5, 5], [0.63, 2.5, 4.8]] }),
  // Two under the wing and one in the tail: MD-11, DC-10, TriStar.
  trijet: plane({ length: 60, span: 51.5, width: 6, wing: { ...swept, at: 0.36, sweep: 0.62, root: 12, tip: 2.6 }, tail: { at: 0.8, span: 19, root: 6.8, tip: 2.4, sweep: 0.68 }, under: [[0.33, 3.2, 6.2]], rear: undefined, }).replace('</g>', `${one(49.5, 4.2, 8.4)}</g>`),
  // Long and thin, with everything at the back: MD-80, 717, 727, Fokker 100.
  md80: plane({ length: 45, span: 32.8, width: 3.4, wing: { at: 0.44, sweep: 0.42, root: 6.6, tip: 1.5 }, tail: { at: 0.93, span: 12.2, root: 3.4, tip: 1.7, sweep: 0.5 }, rear: { at: 0.72, width: 1.8, long: 6 } }),
  // The same, smaller and with a wing that is swept further: CRJ.
  crj: plane({ length: 35, span: 24.9, width: 2.7, wing: { at: 0.43, sweep: 0.56, root: 5.4, tip: 1.3, bend: 0.3 }, tail: { at: 0.92, span: 8.9, root: 2.9, tip: 1.4, sweep: 0.56 }, rear: { at: 0.68, width: 1.7, long: 4.6 } }),
  // Smaller still, and as thin as a pencil: ERJ.
  regional: plane({ length: 29.9, span: 20, width: 2.2, wing: { at: 0.44, sweep: 0.38, root: 4.4, tip: 1.1 }, tail: { at: 0.92, span: 7.6, root: 2.4, tip: 1.2, sweep: 0.44 }, rear: { at: 0.7, width: 1.4, long: 3.8 } }),
  // Short, with a wing that is large for it: Gulfstream, Citation, Challenger.
  bizjet: plane({ length: 21.5, span: 21, width: 2, wing: { at: 0.42, sweep: 0.5, root: 4.6, tip: 1.1, bend: 0.3 }, tail: { at: 0.89, span: 8.4, root: 2.5, tip: 1.2, sweep: 0.56 }, rear: { at: 0.65, width: 1.3, long: 3.6 } }),
  // Straight wing and two propellers: ATR, Saab.
  turboprop: plane({ length: 25, span: 27.1, width: 2.8, wing: { at: 0.4, sweep: 0.04, root: 3, tip: 1.7, bend: 0.5 }, tail: { at: 0.89, span: 8.2, root: 2.4, tip: 1.5, sweep: 0.2 }, props: [[0.3, 4.2, 2.6]] }),
  // Long for its wing, which has two long engines that reach out behind it: Dash 8.
  dash8: plane({ length: 32.8, span: 28.4, width: 2.7, wing: { at: 0.42, sweep: 0.06, root: 3.2, tip: 1.6, bend: 0.5 }, tail: { at: 0.92, span: 9.4, root: 2.5, tip: 1.7, sweep: 0.14 }, props: [[0.31, 4.6, 3.4]], nacelle: 1.7, behind: 4.4 }),
  // Four of them: C-130, A400M, P-3.
  quadprop: plane({ length: 33, span: 40.5, width: 4.2, wing: { at: 0.37, sweep: 0.07, root: 5.2, tip: 2.4, bend: 0.5 }, tail: { at: 0.86, span: 16, root: 4.4, tip: 2.3, sweep: 0.22 }, props: [[0.25, 4.6, 3.8], [0.52, 4.6, 3.8]], fat: 1.2 }),
  // Small, with an engine on each wing: King Air, Baron, Seneca.
  twin: plane({ length: 12.6, span: 15.6, width: 1.5, wing: { at: 0.34, sweep: 0.08, root: 2.4, tip: 1.2, bend: 0.3 }, tail: { at: 0.85, span: 5.8, root: 1.7, tip: 1, sweep: 0.25 }, props: [[0.33, 3, 2]], nacelle: 1 }),
  // One propeller in front: Cessna, Piper, Cirrus, and also a Caravan.
  light: plane({ length: 8.3, span: 11, width: 1.15, wing: { at: 0.24, sweep: 0.02, root: 1.8, tip: 1.5, bend: 0.5 }, tail: { at: 0.84, span: 3.9, root: 1.3, tip: 1, sweep: 0.1 }, spinner: 3 }),
  // A high wing with four engines, and the tail on top: C-17, C-5, Il-76, An-124.
  airlifter: plane({ length: 56, span: 54, width: 7, wing: { at: 0.32, sweep: 0.46, root: 12, tip: 3.2 }, tail: { at: 0.9, span: 20.5, root: 5.4, tip: 2.6, sweep: 0.5 }, under: [[0.34, 3, 6], [0.62, 3, 6]], fat: 1.2 }),
  // All wing: F-16, F-35, Typhoon.
  fighter: filled(shape([[0, 16.5], [1.2, 19.5], [2, 24], [3.1, 27.5], [11.6, 38], [11.6, 41], [3.4, 41.6], [3.4, 43], [7, 46.6], [7, 48.6], [2, 48], [1.6, 49.6], [0, 49.6]])),
  helicopter: sized(
    `<g fill="#fff" stroke="#fff" stroke-width="1.6" stroke-linejoin="round"><path d="${mirrored([[0, 15], [4.2, 17.5], [5.6, 23], [5, 31], [2, 36], [1.1, 53], [6, 53.6], [6, 56], [0, 56.4]])}"/></g>` +
    `<g stroke="#fff" stroke-width="2.6" stroke-linecap="round"><path d="M14.5 9.5 49.5 44.5M49.5 9.5 14.5 44.5"/></g>`,
    0.62
  ),
  glider: plane({ length: 7.6, span: 20, width: 0.9, wing: { at: 0.3, sweep: 0.02, root: 1.05, tip: 0.5, bend: 0.5 }, tail: { at: 0.9, span: 3.2, root: 0.8, tip: 0.5, sweep: 0.1 }, fat: 1.2 }),
  balloon: sized(
    `<g fill="#fff"><path d="M32 8c11 0 18 8 18 18 0 9-8 16-13 21H27c-5-5-13-12-13-21C14 16 21 8 32 8Z"/><rect x="27.5" y="50" width="9" height="7" rx="2"/></g>`,
    0.7
  ),
  drone: sized(
    `<g fill="none" stroke="#fff" stroke-width="3.4" stroke-linecap="round"><path d="M21 21 43 43M43 21 21 43"/><circle cx="18" cy="18" r="7"/><circle cx="46" cy="18" r="7"/><circle cx="18" cy="46" r="7"/><circle cx="46" cy="46" r="7"/></g><rect x="26" y="26" width="12" height="12" rx="4" fill="#fff"/>`,
    0.5
  ),
  vehicle: sized(
    `<rect x="22" y="14" width="20" height="36" rx="7" fill="#fff"/>`,
    0.45
  ),
  // No type: an arrowhead says only where it is going.
  unknown: sized(
    `<path d="M32 10 50 52 32 43 14 52Z" fill="#fff" stroke="#fff" stroke-width="3" stroke-linejoin="round"/>`,
    0.72
  ),
};
