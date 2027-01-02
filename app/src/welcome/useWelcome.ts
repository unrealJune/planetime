import { useState } from 'react';

import { normalizeServerUrl } from '@/data/client';
import { useSession } from '@/data/session';
import { settings } from '@/data/settings';

/** The two steps before the map: which server, then who you are (when it asks). */
export function useWelcome() {
  const { state, connect, signIn, changeServer } = useSession();
  const [address, setAddress] = useState(
    settings.get().serverUrl?.replace(/^https:\/\//, '') ?? ''
  );
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const attempt = async (work: () => Promise<unknown>) => {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      await work();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That didn’t work. Try again.');
    } finally {
      setBusy(false);
    }
  };

  return {
    step: state.at === 'sign-in' ? ('sign-in' as const) : ('server' as const),
    provider: state.at === 'sign-in' ? hostname(state.info.auth.issuer) : null,
    address,
    setAddress,
    busy,
    error: error ?? ('error' in state ? (state.error ?? null) : null),
    /** Takes what the field holds: the last letter typed may not have been reported yet. */
    connect: (typed = address) =>
      attempt(async () => {
        const url = normalizeServerUrl(typed);
        if (!url) throw new Error('Enter your server’s address, like planetime.example.com.');
        try {
          await connect(url);
        } catch (e) {
          throw e instanceof Error && e.message.startsWith('That address')
            ? e
            : new Error('No server answered there. Check the address and your connection.');
        }
      }),
    signIn: () => attempt(signIn),
    back: () => attempt(changeServer),
  };
}

function hostname(url: string | null): string | null {
  try {
    return url ? new URL(url).hostname : null;
  } catch {
    return null;
  }
}
