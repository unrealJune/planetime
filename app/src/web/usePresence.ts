import { type AnimationEvent, useEffect, useEffectEvent, useState } from 'react';

/** Longer than any of the animations. */
const SURELY_GONE_MS = 500;

/** Keeps something on the page while it animates away, and says when it has gone. */
export function usePresence(open: boolean, onGone: () => void) {
  const [present, setPresent] = useState(open);
  if (open && !present) setPresent(true);
  const go = useEffectEvent(() => {
    setPresent(false);
    onGone();
  });
  // A browser that skips the animation never says that it ended, and nothing else could be opened after that.
  useEffect(() => {
    if (open || !present) return;
    const timer = setTimeout(go, SURELY_GONE_MS);
    return () => clearTimeout(timer);
  }, [open, present]);
  return {
    present: open || present,
    leaving: !open,
    onAnimationEnd: (event: AnimationEvent) => {
      if (open || event.target !== event.currentTarget) return;
      setPresent(false);
      onGone();
    },
  };
}
