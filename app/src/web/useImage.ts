import { useEffect, useState } from 'react';

import { useClient } from '@/data/session';

/**
 * An image from the server as an address an <img> can show. An <img> can't send the token, so where the
 * server asks for one the picture is fetched like everything else. Null until it is there, and if it
 * never is.
 */
export function useImage(path: string | null): string | null {
  const client = useClient();
  const open = client.info.auth.mode === 'none';
  const [made, setMade] = useState<{ path: string; url: string } | null>(null);
  useEffect(() => {
    if (!path || open) return;
    const abort = new AbortController();
    let url: string | undefined;
    (async () => {
      const response = await fetch(client.url(path), {
        headers: await client.headers(),
        signal: abort.signal,
      });
      if (!response.ok) return;
      const picture = await response.blob();
      if (abort.signal.aborted) return;
      url = URL.createObjectURL(picture);
      setMade({ path, url });
    })().catch(() => {});
    return () => {
      abort.abort();
      if (url) URL.revokeObjectURL(url);
    };
  }, [client, path, open]);
  if (!path) return null;
  if (open) return client.url(path);
  return made?.path === path ? made.url : null;
}
