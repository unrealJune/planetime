import { type AnimationEvent, useState } from 'react';

/** Keeps something on the page while it animates away, and says when it has gone. */
export function usePresence(open: boolean, onGone: () => void) {
  const [present, setPresent] = useState(open);
  if (open && !present) setPresent(true);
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
