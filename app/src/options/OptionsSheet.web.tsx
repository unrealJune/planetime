import { useEffect, useRef } from 'react';

import { useSession } from '@/data/session';
import { settings, type Settings, useSettings } from '@/data/settings';
import { Icon } from '@/web/Icon';
import { useKey } from '@/web/useKey';
import { usePresence } from '@/web/usePresence';

import { CORRIDORS, MAPS, type OptionsSheetProps, UNITS } from './props';

/** Beside the map, never over the middle of it: a change shows as it is made. */
export function OptionsSheet({ open, onClose, onGone }: OptionsSheetProps) {
  const { present, leaving, onAnimationEnd } = usePresence(open, onGone);
  const title = useRef<HTMLHeadingElement>(null);
  useKey('Escape', open, onClose);
  useEffect(() => {
    if (open) title.current?.focus({ preventScroll: true });
  }, [open]);
  if (!present) return null;
  return (
    <div className="pt">
      <section
        className="island at-right"
        aria-labelledby="options-title"
        data-leaving={leaving}
        onAnimationEnd={onAnimationEnd}
      >
        <div className="panel-head">
          <h2 id="options-title" ref={title} tabIndex={-1}>
            Map options
          </h2>
          <button
            type="button"
            className="round"
            aria-label="Close"
            title="Close"
            onClick={onClose}
          >
            <Icon name="close" size={20} />
          </button>
        </div>
        <div className="scroll">
          <Options />
        </div>
      </section>
    </div>
  );
}

function Options() {
  const s = useSettings();
  const { state, signOut } = useSession();
  if (state.at !== 'ready') return null;
  const { info } = state.client;
  return (
    <div className="panel-body">
      <Choice
        label="Map"
        options={MAPS}
        value={s.mapTheme}
        onChange={(mapTheme: Settings['mapTheme']) => settings.set({ mapTheme })}
      />
      <div style={{ height: 8 }} />
      <Switch
        label="Color by altitude"
        more="Low in warm colors, high in cool"
        on={s.altitudeColors}
        onChange={(altitudeColors) => settings.set({ altitudeColors })}
      />
      <Switch
        label="Call signs"
        on={s.callsigns}
        onChange={(callsigns) => settings.set({ callsigns })}
      />
      <Switch
        label="Aircraft on the ground"
        on={s.ground}
        onChange={(ground) => settings.set({ ground })}
      />
      {info.features.corridors && (
        <Switch
          label="Air corridors"
          more={CORRIDORS}
          on={s.corridors}
          onChange={(corridors) => settings.set({ corridors })}
        />
      )}

      <span className="micro">Units</span>
      <Choice
        label="Units"
        options={UNITS}
        value={s.units}
        onChange={(units: Settings['units']) => settings.set({ units })}
      />
      <p className="quiet">{UNITS.find((u) => u.value === s.units)?.example}</p>

      <span className="micro">Data</span>
      {info.attribution.map((a) =>
        a.url ? (
          <a key={a.text} className="row" href={a.url} target="_blank" rel="noreferrer">
            {a.text}
            <Icon name="open" size={18} />
          </a>
        ) : (
          <div key={a.text} className="row">
            {a.text}
          </div>
        )
      )}

      {info.auth.mode === 'oidc' ? (
        <>
          <span className="micro">Account</span>
          <button type="button" className="row" onClick={() => void signOut()}>
            Sign out
          </button>
        </>
      ) : null}
    </div>
  );
}

function Choice<T extends string>({
  label,
  options,
  value,
  onChange,
}: {
  label: string;
  options: readonly { value: T; label: string }[];
  value: T;
  onChange: (value: T) => void;
}) {
  return (
    <div className="seg" role="radiogroup" aria-label={label}>
      {options.map((o) => (
        <label key={o.value}>
          <input
            type="radio"
            name={label}
            checked={o.value === value}
            onChange={() => onChange(o.value)}
          />
          <span>{o.label}</span>
        </label>
      ))}
    </div>
  );
}

function Switch({
  label,
  more,
  on,
  onChange,
}: {
  label: string;
  more?: string;
  on: boolean;
  onChange: (on: boolean) => void;
}) {
  return (
    <label className="row">
      <span>
        {label}
        {more ? <small>{more}</small> : null}
      </span>
      <input
        type="checkbox"
        role="switch"
        className="switch"
        checked={on}
        onChange={(event) => onChange(event.target.checked)}
      />
    </label>
  );
}
