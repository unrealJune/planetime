import { scrub } from '@/core/otlp';
import { log } from '@/data/telemetry';

const MOST = 20;
const seen = new Set<string>();

/** Sends on what the map engine complains about, each thing once: offline, it repeats itself. */
export function mapProblem(level: 'error' | 'warn', message: string) {
  const words = scrub(message);
  if (seen.size >= MOST || seen.has(words)) return;
  seen.add(words);
  log(level, 'map.error', { message: words });
}
