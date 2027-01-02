import type { Feed } from '@/core/api';
import type { Trouble } from '@/data/sky';

export interface ControlsProps {
  /** The map's own theme: the controls sit on the map, so they follow it and not the system. */
  dark: boolean;
  feed: Feed | null;
  trouble: Trouble;
  /** A bar while only the map is there, a button beside an open flight, and nothing beside the search itself. */
  search: 'bar' | 'button' | null;
  covered: number;
  onSearch: () => void;
  onOptions: () => void;
  onLocate: () => void;
  onNorth: () => void;
  /** Only the web page has buttons for it. */
  onZoom: (step: number) => void;
}
