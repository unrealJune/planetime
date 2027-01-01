/** What a flip-dot board shows, as lit dots on a grid. The 5×7 letters are Shoreline's. */

const LETTERS: Record<string, readonly number[]> = {
  A: [14, 17, 17, 31, 17, 17, 17],
  B: [30, 17, 17, 30, 17, 17, 30],
  C: [14, 17, 16, 16, 16, 17, 14],
  D: [30, 17, 17, 17, 17, 17, 30],
  E: [31, 16, 16, 30, 16, 16, 31],
  F: [31, 16, 16, 30, 16, 16, 16],
  G: [14, 17, 16, 23, 17, 17, 14],
  H: [17, 17, 17, 31, 17, 17, 17],
  I: [14, 4, 4, 4, 4, 4, 14],
  J: [7, 2, 2, 2, 2, 18, 12],
  K: [17, 18, 20, 24, 20, 18, 17],
  L: [16, 16, 16, 16, 16, 16, 31],
  M: [17, 27, 21, 21, 17, 17, 17],
  N: [17, 25, 21, 19, 17, 17, 17],
  O: [14, 17, 17, 17, 17, 17, 14],
  P: [30, 17, 17, 30, 16, 16, 16],
  Q: [14, 17, 17, 17, 21, 18, 13],
  R: [30, 17, 17, 30, 20, 18, 17],
  S: [14, 17, 16, 14, 1, 17, 14],
  T: [31, 4, 4, 4, 4, 4, 4],
  U: [17, 17, 17, 17, 17, 17, 14],
  V: [17, 17, 17, 17, 17, 10, 4],
  W: [17, 17, 17, 21, 21, 21, 10],
  X: [17, 17, 10, 4, 10, 17, 17],
  Y: [17, 17, 10, 4, 4, 4, 4],
  Z: [31, 1, 2, 4, 8, 16, 31],
  0: [14, 17, 19, 21, 25, 17, 14],
  1: [4, 12, 4, 4, 4, 4, 14],
  2: [14, 17, 1, 6, 8, 16, 31],
  3: [14, 17, 1, 6, 1, 17, 14],
  4: [2, 6, 10, 18, 31, 2, 2],
  5: [31, 16, 30, 1, 1, 17, 14],
  6: [14, 16, 16, 30, 17, 17, 14],
  7: [31, 1, 2, 4, 8, 8, 8],
  8: [14, 17, 17, 14, 17, 17, 14],
  9: [14, 17, 17, 15, 1, 1, 14],
  '-': [0, 0, 0, 31, 0, 0, 0],
};

/** Seen from above, flying to the right. */
const PLANE = [0b0010000, 0b0011000, 0b1001100, 0b1111111, 0b1001100, 0b0011000, 0b0010000];
const PLANE_WIDTH = 7;

const LETTER_WIDTH = 5;
const LETTER_STEP = LETTER_WIDTH + 1;
export const ROWS = 7;

export interface Dot {
  col: number;
  row: number;
  /** Part of the way still to fly: lit, but held back. */
  dim?: boolean;
}

export interface Board {
  cols: number;
  dots: Dot[];
}

const widthOf = (text: string) => Math.max(0, text.length * LETTER_STEP - 1);

function draw(glyph: readonly number[], width: number, at: number): Dot[] {
  return glyph.flatMap((bits, row) =>
    Array.from({ length: width }, (_, col) => col)
      .filter((col) => (bits >> (width - 1 - col)) & 1)
      .map((col) => ({ col: at + col, row }))
  );
}

const write = (text: string, at: number) =>
  [...text.toUpperCase()].flatMap((c, i) =>
    draw(LETTERS[c] ?? [], LETTER_WIDTH, at + i * LETTER_STEP)
  );

export const textBoard = (text: string): Board => ({ cols: widthOf(text), dots: write(text, 0) });

/** "MCO ····✈ · · CVG": the aircraft stands as far along the line as it is along the flight. */
export function routeBoard(from: string, to: string, fraction: number, cols = 63): Board {
  const start = widthOf(from) + 2;
  const end = cols - widthOf(to) - 2;
  const room = Math.max(0, end - start - PLANE_WIDTH);
  const nose = start + Math.round(room * Math.max(0, Math.min(1, fraction)));
  const dots = [...write(from, 0), ...write(to, cols - widthOf(to))];
  const middle = (ROWS - 1) / 2;
  for (let col = start; col < nose - 1; col++) dots.push({ col, row: middle });
  for (let col = end - 1; col > nose + PLANE_WIDTH; col -= 2)
    dots.push({ col, row: middle, dim: true });
  return { cols, dots: [...dots, ...draw(PLANE, PLANE_WIDTH, nose)] };
}
