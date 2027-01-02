import { type PointerEvent, useEffect, useMemo, useRef, useState } from 'react';

import type { Aircraft, Airline, Detail, Shape } from '@/core/api';
import { arrivalOf, emergencyOf, phaseOf, subtitleOf, titleOf } from '@/core/describe';
import { routeBoard } from '@/core/flipdot';
import { altitude, speed, track } from '@/core/units';
import { useSettings } from '@/data/settings';
import { serverNow, usePhoto } from '@/data/sky';
import { useMapPalette } from '@/map/palette';
import { FlipBoard } from '@/web/FlipBoard';
import { Icon } from '@/web/Icon';
import { useWide } from '@/web/layout';
import { useImage } from '@/web/useImage';
import { useKey } from '@/web/useKey';
import { usePresence } from '@/web/usePresence';

import type { FlightSheetProps } from './props';
import { factsOf, legsOf, routeNoteOf } from './rows';

/** An island beside the map, or over its lower edge in a narrow window, where it pulls up to full height. */
export function FlightSheet(props: FlightSheetProps) {
  const { open, onCovered, onClose } = props;
  // The flight is already deselected while its island leaves, and an empty one couldn't.
  const [last, setLast] = useState(props);
  if (props.aircraft && (props.aircraft !== last.aircraft || props.detail !== last.detail))
    setLast(props);
  const { aircraft, detail, lost } = props.aircraft ? props : last;
  const { present, leaving, onAnimationEnd } = usePresence(open, props.onGone);
  const wide = useWide();
  /** The flight that has been pulled up to full height. The next one starts small again. */
  const [pulledUp, setPulledUp] = useState<string | null>(null);
  const island = useRef<HTMLElement>(null);
  const pull = useRef<number | null>(null);
  const hex = aircraft?.hex;
  const large = hex != null && pulledUp === hex;
  const setLarge = (next: boolean) => setPulledUp(next && hex ? hex : null);

  useKey('Escape', open, onClose);

  const there = present && hex != null;
  useEffect(() => {
    if (!there || !open) return;
    // Beside the map it covers no height, but the map still has to know it is there.
    onCovered(wide ? 1 : island.current!.offsetHeight + 8);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [there, open, wide]);

  useEffect(() => {
    if (!open || !hex) return;
    island.current?.querySelector('.scroll')?.scrollTo(0, 0);
    // Whatever opened it may be gone, such as a search result: reading goes on from the flight's name.
    island.current?.querySelector('h2')?.focus({ preventScroll: true });
  }, [open, hex]);

  if (!there) return null;

  const grab = {
    onPointerDown: (event: PointerEvent) => {
      if (wide || (event.target as Element).closest('.round')) return;
      pull.current = event.clientY;
      event.currentTarget.setPointerCapture(event.pointerId);
    },
    onPointerUp: (event: PointerEvent) => {
      if (pull.current == null) return;
      const by = event.clientY - pull.current;
      pull.current = null;
      if (by < -24) setLarge(true);
      else if (by > 24 && large) setLarge(false);
      else if (by > 24) onClose();
    },
  };

  return (
    <div className="pt">
      <section
        ref={island}
        className="island at-left"
        aria-labelledby="flight-name"
        data-leaving={leaving}
        data-large={large}
        onAnimationEnd={onAnimationEnd}
      >
        <button
          type="button"
          className="grabber"
          aria-label={large ? 'Show less' : 'Show more'}
          aria-expanded={large}
          onClick={() => setLarge(!large)}
        />
        <div className="flight-head" {...grab}>
          <Head {...props} aircraft={aircraft!} detail={detail} />
        </div>
        <div className="scroll">
          <Body aircraft={aircraft!} detail={detail} lost={lost} />
        </div>
      </section>
    </div>
  );
}

function Head({
  aircraft: a,
  detail,
  focus,
  onRoute,
  onClose,
}: FlightSheetProps & { aircraft: Aircraft }) {
  const flight = detail?.flight;
  const onRouteView = focus === 'route';
  const label = onRouteView ? 'Follow the aircraft' : 'Show the route';
  return (
    <>
      <Logo airline={flight?.airline ?? null} shape={a.shape} />
      <div className="flight-name">
        <h2 id="flight-name" tabIndex={-1}>
          {titleOf(a, detail)}
        </h2>
        <p>{subtitleOf(a, detail)}</p>
      </div>
      {flight?.origin || flight?.destination ? (
        <button type="button" className="round" aria-label={label} title={label} onClick={onRoute}>
          <Icon name={onRouteView ? 'flight' : 'route'} size={20} />
        </button>
      ) : null}
      <button type="button" className="round" aria-label="Close" title="Close" onClick={onClose}>
        <Icon name="close" size={20} />
      </button>
    </>
  );
}

function Logo({ airline }: { airline: Airline | null; shape: Shape }) {
  const url = useImage(airline?.logoUrl ?? null);
  const [failed, setFailed] = useState<string | null>(null);
  if (url && failed !== url)
    return <img className="logo" src={url} alt="" onError={() => setFailed(url)} />;
  return (
    <span className="logo">
      <Icon name="flight" size={20} />
    </span>
  );
}

function Body({
  aircraft: a,
  detail,
  lost,
}: {
  aircraft: Aircraft;
  detail: Detail | null;
  lost: boolean;
}) {
  const { units } = useSettings();
  const emergency = emergencyOf(a);
  const note = routeNoteOf(detail);
  const legs = legsOf(detail);
  return (
    <div className="flight-body">
      {emergency ? (
        <p className="alarm" role="alert">
          <Icon name="warning" size={20} />
          {emergency}
        </p>
      ) : null}

      <Route detail={detail} />

      <dl className="band">
        <div>
          <dt className="micro">Altitude</dt>
          <dd>{altitude(a.altitude, a.onGround, units)}</dd>
        </div>
        <div>
          <dt className="micro">Speed</dt>
          <dd>{speed(a.speed, units)}</dd>
        </div>
        <div>
          <dt className="micro">Track</dt>
          <dd>{track(a.track)}</dd>
        </div>
      </dl>

      <p className="phase">
        {lost
          ? 'Out of range. This is where it was last seen.'
          : [phaseOf(a, detail), arrivalOf(detail, serverNow())].filter(Boolean).join(' · ')}
      </p>

      {legs.length > 0 ? (
        <div className="legs">
          {legs.map((leg) => (
            <div key={leg.title} className="leg">
              <span className="micro">{leg.title}</span>
              <strong>{leg.time}</strong>
              {leg.note ? <p className={leg.late ? 'late' : 'on-time'}>{leg.note}</p> : null}
            </div>
          ))}
        </div>
      ) : null}

      <dl className="facts">
        {factsOf(a, detail, units).map((row) => (
          <div key={row.label}>
            <dt>{row.label}</dt>
            <dd>{row.value}</dd>
          </div>
        ))}
      </dl>
      {note ? <p className="quiet">{note}</p> : null}

      <Airframe aircraft={a} detail={detail} />
    </div>
  );
}

/** The one loud thing on the page: the flight as a departure board would show it. */
function Route({ detail }: { detail: Detail | null }) {
  const palette = useMapPalette();
  const origin = detail?.flight?.origin ?? null;
  const destination = detail?.flight?.destination ?? null;
  const from = origin ? (origin.iata ?? origin.icao) : '---';
  const to = destination ? (destination.iata ?? destination.icao) : '---';
  // In steps the board can show, so that it isn't drawn again for nothing.
  const fraction = Math.round((detail?.progress?.fraction ?? 0.5) * 50) / 50;
  const board = useMemo(() => routeBoard(from, to, fraction), [from, to, fraction]);
  if (!origin && !destination) return null;
  return (
    <>
      <FlipBoard
        board={board}
        theme={palette.dark ? 'shore' : 'paper'}
        label={`${origin?.name ?? 'Unknown origin'} to ${destination?.name ?? 'unknown destination'}`}
      />
      <p className="ends" aria-hidden="true">
        <span>{origin?.shortName ?? 'Unknown'}</span>
        <span>{destination?.shortName ?? 'Unknown'}</span>
      </p>
    </>
  );
}

function Airframe({ aircraft, detail }: { aircraft: Aircraft; detail: Detail | null }) {
  const { photo } = usePhoto(aircraft.hex);
  const url = useImage(photo?.imageUrl ?? null);
  const airframe = detail?.airframe;
  const registration = airframe?.registration ?? aircraft.registration;
  const name =
    airframe?.name ?? [airframe?.manufacturer, airframe?.model].filter(Boolean).join(' ');
  if (!name && !registration && !photo) return null;
  const credit = photo && [`© ${photo.author ?? 'Unknown'}`, photo.license].filter(Boolean);
  return (
    <>
      <div className="airframe">
        <h3>{name || aircraft.typeCode || 'Aircraft'}</h3>
        {registration ? <span className="figure">{registration}</span> : null}
      </div>
      {photo ? (
        <div className="photo" style={{ aspectRatio: `${photo.width} / ${photo.height}` }}>
          {url ? (
            <img className="photo" src={url} alt={`Photo of ${registration ?? 'the aircraft'}`} />
          ) : null}
        </div>
      ) : null}
      {credit ? (
        photo.sourceUrl ? (
          <a className="photo-credit" href={photo.sourceUrl} target="_blank" rel="noreferrer">
            {credit.join(' · ')}
            <Icon name="open" size={14} />
          </a>
        ) : (
          <p className="photo-credit">{credit.join(' · ')}</p>
        )
      ) : null}
    </>
  );
}
