import { useEffect, useRef } from 'react';

import { type Board, ROWS } from '@/core/flipdot';

const CELL = 5.4;
const DOT = 4;
const PAD = 11;
const SWEEP_MS = 700;

/** Shifts a dot up or down the color ramp by less than a step, so the steps don't show as bands. */
const BAYER = [
  [0, 8, 2, 10],
  [12, 4, 14, 6],
  [3, 11, 1, 9],
  [15, 7, 13, 5],
];

/**
 * An electromechanical dot board. The dots flip open in a sweep when it first appears, and simply change
 * after that.
 */
export function FlipBoard({ board, label, theme }: { board: Board; label: string; theme: string }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const shown = useRef(false);
  const width = PAD * 2 + (board.cols - 1) * CELL + DOT;
  const height = PAD * 2 + (ROWS - 1) * CELL + DOT;

  useEffect(() => {
    const surface = canvas.current!;
    const ctx = surface.getContext('2d')!;
    const scale = Math.min(window.devicePixelRatio || 1, 3) * 1.25;
    surface.width = Math.round(width * scale);
    surface.height = Math.round(height * scale);
    const css = getComputedStyle(surface);
    const ramp = css.getPropertyValue('--dots').split(/,\s*(?=#)/);
    const off = css.getPropertyValue('--dot-off');
    const face = css.getPropertyValue('--board');

    /** `swept`: how far the sweep has come, 1 and over being done. */
    const draw = (swept: number) => {
      ctx.setTransform(scale, 0, 0, scale, 0, 0);
      ctx.fillStyle = face;
      ctx.fillRect(0, 0, width, height);
      ctx.fillStyle = off;
      for (let row = 0; row < ROWS; row++)
        for (let col = 0; col < board.cols; col++)
          ctx.fillRect(PAD + col * CELL, PAD + row * CELL, DOT, DOT);
      for (const { col, row, dim } of board.dots) {
        const diagonal = (col + row * 0.6) / (board.cols + ROWS);
        const open = Math.max(0, Math.min(1, (swept * 1.2 - diagonal) / 0.15));
        if (!open) continue;
        const jitter = (BAYER[row % 4]![col % 4]! + 0.5) / 16 - 0.5;
        const step = Math.round((col / (board.cols - 1)) * (ramp.length - 1) + jitter);
        ctx.globalAlpha = dim ? 0.5 : 1;
        ctx.fillStyle = ramp[Math.max(0, Math.min(ramp.length - 1, step))]!.trim();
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
