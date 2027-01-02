import { useEffect } from 'react';

import { useBearing } from '@/map/bearing';
import { Icon, type IconName } from '@/web/Icon';
import { useWide } from '@/web/layout';
import { useKey } from '@/web/useKey';

import type { ControlsProps } from './controlsProps';
import { noticeOf } from './notice';

function Fab({ icon, label, onClick }: { icon: IconName; label: string; onClick: () => void }) {
  return (
    <button type="button" className="fab" aria-label={label} title={label} onClick={onClick}>
      <Icon name={icon} />
    </button>
  );
}

/** Only when the map has been turned: by the right mouse button, two fingers, or Shift and an arrow. */
function Compass({ onNorth }: { onNorth: () => void }) {
  const bearing = useBearing();
  if (bearing === 0) return null;
  return (
    <button
      type="button"
      className="fab"
      aria-label="Turn the map to north"
      title="Turn the map to north"
      onClick={onNorth}
    >
      <span className="needle" style={{ transform: `rotate(${-bearing}deg)` }}>
        N
      </span>
    </button>
  );
}

/** What floats over the map. A wide window has room for search beside an open flight. */
export function Controls(props: ControlsProps) {
  const wide = useWide();
  const notice = noticeOf(props.feed, props.trouble);
  const { dark } = props;
  // The whole page goes with the map: dark glass on a dark map, paper on a light one.
  useEffect(() => {
    document.documentElement.dataset.theme = dark ? 'shore' : 'paper';
    document
      .querySelector('meta[name="theme-color"]')
      ?.setAttribute('content', dark ? '#233549' : '#f1f3f1');
  }, [dark]);
  useKey('/', true, props.onSearch);

  return (
    <div className="pt" style={{ position: 'absolute', inset: 0, pointerEvents: 'none' }}>
      <div style={{ display: 'contents', pointerEvents: 'auto' }}>
        {wide || props.search === 'bar' ? (
          <button type="button" className="search-pill" onClick={props.onSearch}>
            <Icon name="search" />
            Flights, aircraft, airports
            <kbd aria-hidden="true">/</kbd>
          </button>
        ) : null}

        <div className="edge top">
          <Fab icon="tune" label="Map options" onClick={props.onOptions} />
          {!wide && props.search === 'button' ? (
            <Fab icon="search" label="Search" onClick={props.onSearch} />
          ) : null}
          <Compass onNorth={props.onNorth} />
        </div>

        <div
          className="edge bottom"
          style={
            wide
              ? undefined
              : {
                  bottom: props.covered
                    ? `calc(${props.covered + 12}px + env(safe-area-inset-bottom))`
                    : 'calc(76px + env(safe-area-inset-bottom))',
                }
          }
        >
          <div className="zoom">
            <button
              type="button"
              aria-label="Zoom in"
              title="Zoom in"
              onClick={() => props.onZoom(1)}
            >
              <Icon name="add" />
            </button>
            <button
              type="button"
              aria-label="Zoom out"
              title="Zoom out"
              onClick={() => props.onZoom(-1)}
            >
              <Icon name="remove" />
            </button>
          </div>
          <Fab icon="locate" label="My location" onClick={props.onLocate} />
        </div>

        {/* Their licenses ask for it, and ask that it can be seen. */}
        <p
          className="credit"
          style={
            wide
              ? undefined
              : { bottom: props.covered ? props.covered + 12 : 72, left: 16, transform: 'none' }
          }
        >
          <a href="https://openmaptiles.org/" target="_blank" rel="noreferrer">
            © OpenMapTiles
          </a>{' '}
          <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noreferrer">
            © OpenStreetMap
          </a>
        </p>

        <div role="status">
          {notice ? (
            <p className="notice">
              <Icon name={notice.icon === 'cloud_off' ? 'offline' : 'warning'} size={18} />
              {notice.text}
            </p>
          ) : null}
        </div>
      </div>
    </div>
  );
}
