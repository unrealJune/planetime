import { type KeyboardEvent, useEffect, useRef, useState } from 'react';

import { altitude } from '@/core/units';
import { useSettings } from '@/data/settings';
import { Icon, type IconName } from '@/web/Icon';
import { usePresence } from '@/web/usePresence';

import { placeOf, type SearchSheetProps } from './props';
import { useSearch } from './useSearch';

interface Hit {
  key: string;
  icon: IconName;
  title: string;
  more: string | null;
  figure: string;
  run: () => void;
}

/** The search pill, opened: it has a field in it now, and results under it. */
export function SearchSheet(props: SearchSheetProps) {
  const { present, leaving, onAnimationEnd } = usePresence(props.open, props.onGone);
  if (!present) return null;
  return (
    <div className="pt">
      <section
        className="island at-search"
        aria-label="Search"
        data-leaving={leaving}
        onAnimationEnd={onAnimationEnd}
      >
        <Search {...props} />
      </section>
    </div>
  );
}

function Search({ open, onAircraft, onAirport, onClose }: SearchSheetProps) {
  const { units } = useSettings();
  const field = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState('');
  const [marked, setMarked] = useState(0);
  const search = useSearch(query);
  const results = 'results' in search ? search.results : null;
  useEffect(() => {
    if (open) field.current?.focus();
  }, [open]);

  const aircraft: Hit[] = (results?.aircraft ?? []).map(({ aircraft: a, title, subtitle }) => ({
    key: a.hex,
    icon: 'flight',
    title,
    more: subtitle,
    figure: altitude(a.altitude, a.onGround, units),
    run: () => onAircraft(a),
  }));
  const airports: Hit[] = (results?.airports ?? []).map((a) => ({
    key: a.icao,
    icon: 'place',
    title: a.name,
    more: placeOf(a) || null,
    figure: a.iata ?? a.icao,
    run: () => onAirport(a),
  }));
  const hits = [...aircraft, ...airports];
  const at = Math.min(marked, hits.length - 1);

  const onKeyDown = (event: KeyboardEvent) => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key];
    if (step && hits.length) setMarked((at + step + hits.length) % hits.length);
    else if (event.key === 'Enter') hits[at]?.run();
    else if (event.key === 'Escape') onClose();
    else return;
    event.preventDefault();
  };
  useEffect(() => {
    document.getElementById(`hit-${at}`)?.scrollIntoView({ block: 'nearest' });
  }, [at]);

  const hint = {
    idle: 'A flight number like DL2824, a registration like N3764D, or an airport.',
    searching: results ? null : 'Searching…',
    found: null,
    nothing: 'Nothing by that name is flying within range, and no airport has it.',
    failed: 'The search didn’t get through. Try again.',
  }[search.at];

  return (
    <>
      <div className="search-row">
        <Icon name="search" />
        <input
          ref={field}
          type="text"
          role="combobox"
          aria-label="Flights, aircraft, airports"
          aria-expanded={hits.length > 0}
          aria-controls="hits"
          aria-autocomplete="list"
          aria-activedescendant={hits.length ? `hit-${at}` : undefined}
          placeholder="Flights, aircraft, airports"
          autoComplete="off"
          autoCorrect="off"
          autoCapitalize="characters"
          spellCheck={false}
          enterKeyHint="search"
          value={query}
          onChange={(event) => {
            setQuery(event.target.value);
            setMarked(0);
          }}
          onKeyDown={onKeyDown}
        />
        <button
          type="button"
          className="round"
          style={{ borderColor: 'transparent' }}
          aria-label="Close search"
          onClick={onClose}
        >
          <Icon name="close" size={20} />
        </button>
      </div>
      <p className="hint" role="status" hidden={!hint} style={{ paddingTop: 0 }}>
        {hint}
      </p>
      <div id="hits" role="listbox" aria-label="Results" className="scroll">
        {hits.length ? (
          <div className="results">
            {[
              { title: 'Aircraft', from: 0, list: aircraft },
              { title: 'Airports', from: aircraft.length, list: airports },
            ]
              .filter((group) => group.list.length)
              .map((group) => (
                <div key={group.title} role="group" aria-label={group.title}>
                  <span className="micro" aria-hidden="true">
                    {group.title}
                  </span>
                  {group.list.map((hit, i) => (
                    <div
                      key={hit.key}
                      id={`hit-${group.from + i}`}
                      role="option"
                      aria-selected={group.from + i === at}
                      className="hit"
                      onPointerMove={() => setMarked(group.from + i)}
                      onClick={hit.run}
                    >
                      <Icon name={hit.icon} size={20} />
                      <span className="hit-text">
                        <span className="hit-title">{hit.title}</span>
                        {hit.more ? <span className="hit-more">{hit.more}</span> : null}
                      </span>
                      <span className="figure">{hit.figure}</span>
                    </div>
                  ))}
                </div>
              ))}
          </div>
        ) : null}
      </div>
    </>
  );
}
