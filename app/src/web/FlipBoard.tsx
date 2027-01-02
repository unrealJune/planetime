import { useEffect, useRef } from 'react';

import { type Board, CELL, colorOf, DOT, PAD, PAINT, ROWS, sizeOf } from '@/core/flipdot';

const SWEEP_MS = 700;

/**
 * An electromechanical dot board. The dots flip open in a sweep when it first appears, and simply change
 * after that.
 */
export function FlipBoard({
  board,
  label,
  theme,
}: {
  board: Board;
  label: string;
  theme: keyof typeof PAINT;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const shown = useRef(false);
  const { width, height } = sizeOf(board);

  useEffect(() => {
    const surface = canvas.current!;
    const ctx = surface.getContext('2d')!;
    const scale = Math.min(window.devicePixelRatio || 1, 3) * 1.25;
    surface.width = Math.round(width * scale);
    surface.height = Math.round(height * scale);
    const { face, off, ramp } = PAINT[theme];

    /** `swept`: how far the sweep has come, 1 and over being done. */
    const draw = (swept: number) => {
      ctx.setTransform(scale, 0, 0, scale, 0, 0);
      ctx.fillStyle = face;
      ctx.fillRect(0, 0, width, height);
      ctx.fillStyle = off;
      for (let row = 0; row < ROWS; row++)
        for (let col = 0; col < board.cols; col++)
          ctx.fillRect(PAD + col * CELL, PAD + row * CELL, DOT, DOT);
      for (const dot of board.dots) {
        const { col, row, dim } = dot;
        const diagonal = (col + row * 0.6) / (board.cols + ROWS);
        const open = Math.max(0, Math.min(1, (swept * 1.2 - diagonal) / 0.15));
        if (!open) continue;
        ctx.globalAlpha = dim ? 0.5 : 1;
        ctx.fillStyle = colorOf(dot, board.cols, ramp);
        const across = DOT * Math.sin((open * Math.PI) / 2);
        ctx.fillRect(PAD + col * CELL + (DOT - across) / 2, PAD + row * CELL, across, DOT);
        ctx.globalAlpha = 1;
      }
    };

    const still = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    // A hidden tab draws no frames, and would come back to an empty board.
    if (shown.current || still || document.hidden) {
      shown.current = true;
      draw(1);
      return;
    }
    let start: number | undefined;
    let frame = requestAnimationFrame(function step(now) {
      start ??= now;
      const swept = (now - start) / SWEEP_MS;
      draw(Math.min(swept, 1));
      if (swept < 1) frame = requestAnimationFrame(step);
      else shown.current = true;
    });
    return () => cancelAnimationFrame(frame);
  }, [board, width, height, theme]);

  return (
    <canvas
      ref={canvas}
      className="board"
      role="img"
      aria-label={label}
      style={{ aspectRatio: `${width} / ${height}` }}
    />
  );
}
