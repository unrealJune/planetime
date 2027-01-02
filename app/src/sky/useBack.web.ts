import { useEffect, useEffectEvent, useState } from 'react';

/** The router writes the address down a moment after it has changed, and that has to come first. */
const ROUTER_MS = 120;

/** The browser's back button, or a phone's, closes what is open instead of leaving the page. */
export function useBack(open: boolean, onBack: () => void) {
  const back = useEffectEvent(onBack);
  /** Counts the steps taken back, because each uses up the entry that was made for it. */
  const [steps, setSteps] = useState(0);
  useEffect(() => {
    if (!open) return;
    let used = true;
    const timer = setTimeout(() => {
      // The same page once more, with the router's own notes on it, so that it has nothing to do when this is undone.
      window.history.pushState(window.history.state, '');
      used = false;
    }, ROUTER_MS);
    const popped = () => {
      if (used) return;
      used = true;
      back();
      setSteps((n) => n + 1);
    };
    window.addEventListener('popstate', popped);
    return () => {
      clearTimeout(timer);
      window.removeEventListener('popstate', popped);
      if (!used) window.history.back();
    };
  }, [open, steps]);
}
