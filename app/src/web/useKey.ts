import { useEffect, useEffectEvent } from 'react';

/** A key that works anywhere on the page, except while somebody is typing. */
export function useKey(key: string, on: boolean, run: () => void) {
  const press = useEffectEvent((event: KeyboardEvent) => {
    if (event.key !== key || event.metaKey || event.ctrlKey || event.altKey) return;
    if (event.target instanceof HTMLInputElement && event.target.type === 'text') return;
    event.preventDefault();
    run();
  });
  useEffect(() => {
    if (!on) return;
    window.addEventListener('keydown', press);
    return () => window.removeEventListener('keydown', press);
  }, [on, key]);
}
