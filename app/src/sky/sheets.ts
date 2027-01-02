import { useCallback, useState } from 'react';

export type Sheet = 'flight' | 'search' | 'options';

interface State {
  /** On screen, or still sliding away. */
  showing: Sheet | null;
  /** What to present once `showing` has gone. `undefined`: nothing is leaving. */
  next: Sheet | null | undefined;
}

/**
 * One sheet at a time. Asking for another sends the current one away first and presents the next when
 * it has gone, because a sheet can't be presented over one that is leaving.
 */
export function useSheets() {
  const [{ showing, next }, set] = useState<State>({ showing: null, next: undefined });

  const show = useCallback((sheet: Sheet | null) => {
    set((s) => {
      if (s.showing == null) return { showing: sheet, next: undefined };
      if (s.showing === sheet) return { showing: sheet, next: undefined };
      return { showing: s.showing, next: sheet };
    });
  }, []);

  /** A sheet finished leaving. `then` is what to return to if nothing was waiting. */
  const gone = useCallback((sheet: Sheet, then: Sheet | null) => {
    set((s) => (s.showing === sheet ? { showing: s.next ?? then, next: undefined } : s));
  }, []);

  return {
    showing,
    /** What is open, or will be once another has left. */
    coming: next === undefined ? showing : next,
    isOpen: (sheet: Sheet) => showing === sheet && next === undefined,
    show,
    gone,
  };
}
