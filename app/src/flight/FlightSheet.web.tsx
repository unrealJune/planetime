import { type PointerEvent, useEffect, useRef, useState } from 'react';

import type { Aircraft, Airline, Detail, Shape } from '@/core/api';
import { emergencyOf, statusOf, subtitleOf, titleOf } from '@/core/describe';
import { altitude, speed, track } from '@/core/units';
import { useSettings } from '@/data/settings';
import { serverNow, useLivery, usePhoto } from '@/data/sky';
import { useMapPalette } from '@/map/palette';
import { FlipBoard } from '@/web/FlipBoard';
import { Icon } from '@/web/Icon';
import { useWide } from '@/web/layout';
import { useImage } from '@/web/useImage';
import { useKey } from '@/web/useKey';
import { usePresence } from '@/web/usePresence';

import type { FlightSheetProps } from './props';
import { factsOf, legsOf, liveryWords, routeNoteOf } from './rows';
import { useBoard } from './useBoard';
import { useProfile } from './useProfile';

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

      <p className="phase">{statusOf(a, detail, lost, serverNow())}</p>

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

      <Climb detail={detail} />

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

/** As wide as the island has room for. It is scaled to what there is. */
const CURVE = { width: 344, height: 92 };

/** How high it was and will be, along the way. */
function Climb({ detail }: { detail: Detail | null }) {
  const { dark } = useMapPalette();
  const profile = useProfile(detail, CURVE, dark, dark ? '#0E1A22' : '#FFFFFF');
  if (!profile) return null;
  return (
    <div className="climb">
      <div>
        <span className="micro">{profile.title}</span>
        <span className="micro">{profile.highest}</span>
      </div>
      <img src={profile.picture} alt={profile.label} {...CURVE} />
      {profile.note ? <p>{profile.note}</p> : null}
    </div>
  );
}

/** The one loud thing on the page: the flight as a departure board would show it. */
function Route({ detail }: { detail: Detail | null }) {
  const palette = useMapPalette();
  const { board, label, origin, destination } = useBoard(detail);
  if (!origin && !destination) return null;
  return (
    <>
      <FlipBoard board={board} theme={palette.dark ? 'shore' : 'paper'} label={label} />
      <p className="ends" aria-hidden="true">
        <span>{origin?.shortName ?? 'Unknown'}</span>
        <span>{destination?.shortName ?? 'Unknown'}</span>
      </p>
    </>
  );
}

function Airframe({ aircraft, detail }: { aircraft: Aircraft; detail: Detail | null }) {
  const { about: photo } = usePhoto(aircraft.hex);
  const url = useImage(photo?.imageUrl ?? null);
  const { about: livery } = useLivery(aircraft.hex);
  const drawing = useImage(livery?.imageUrl ?? null);
  const airframe = detail?.airframe;
  const registration = airframe?.registration ?? aircraft.registration;
  const name =
    airframe?.name ?? [airframe?.manufacturer, airframe?.model].filter(Boolean).join(' ');
  if (!name && !registration && !photo && !livery) return null;
  const words = livery && liveryWords(livery);
  return (
    <>
      <div className="airframe">
        <h3>{name || aircraft.typeCode || 'Aircraft'}</h3>
        {registration ? <span className="figure">{registration}</span> : null}
      </div>
      {livery && words ? (
        <>
          <div className="livery">
            <div style={{ aspectRatio: `${livery.width} / ${livery.height}` }}>
              {drawing ? (
                <img src={drawing} alt={`${words.name ?? 'The aircraft'}, drawn from the side`} />
              ) : null}
            </div>
          </div>
          {words.name ? <p className="livery-name">{words.name}</p> : null}
          <Credit text={words.credit} url={livery.sourceUrl} />
        </>
      ) : null}
      {photo ? (
        <div className="photo" style={{ aspectRatio: `${photo.width} / ${photo.height}` }}>
          {url ? (
            <img className="photo" src={url} alt={`Photo of ${registration ?? 'the aircraft'}`} />
          ) : null}
        </div>
      ) : null}
      {photo ? (
        <Credit
          text={[`© ${photo.author ?? 'Unknown'}`, photo.license].filter(Boolean).join(' · ')}
          url={photo.sourceUrl}
        />
      ) : null}
    </>
  );
}

function Credit({ text, url }: { text: string; url: string | null }) {
  if (!url) return <p className="photo-credit">{text}</p>;
  return (
    <a className="photo-credit" href={url} target="_blank" rel="noreferrer">
      {text}
      <Icon name="open" size={14} />
    </a>
  );
}
