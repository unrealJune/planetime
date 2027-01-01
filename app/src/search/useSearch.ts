import { useEffect, useState } from 'react';

import type { SearchResults } from '@/core/api';
import { useClient } from '@/data/session';

export type Search =
  | { at: 'idle' }
  | { at: 'searching'; results: SearchResults | null }
  | { at: 'found'; results: SearchResults }
  | { at: 'nothing' }
  | { at: 'failed' };

const PAUSE_MS = 300;

/** Searches as you type, once you pause. Old results stay up until the new ones are in. */
export function useSearch(query: string): Search {
  const client = useClient();
  /** What came back last, and for which words. */
  const [answer, setAnswer] = useState<{ text: string; results: SearchResults | null } | null>(
    null
  );
  const text = query.trim();
  const enough = text.length >= 2;
  useEffect(() => {
    if (!enough) return;
    const abort = new AbortController();
    const timer = setTimeout(() => {
      client.search(text, abort.signal).then(
        (results) => !abort.signal.aborted && setAnswer({ text, results }),
        () => !abort.signal.aborted && setAnswer({ text, results: null })
      );
    }, PAUSE_MS);
    return () => {
      clearTimeout(timer);
      abort.abort();
    };
  }, [client, text, enough]);

  if (!enough) return { at: 'idle' };
  const results = answer?.results ?? null;
  const any = results != null && results.aircraft.length + results.airports.length > 0;
  if (answer?.text !== text) return { at: 'searching', results: any ? results : null };
  if (!results) return { at: 'failed' };
  return any ? { at: 'found', results } : { at: 'nothing' };
}
