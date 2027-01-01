import type { Feed } from '@/core/api';
import type { Trouble } from '@/data/sky';

export interface Notice {
  text: string;
  symbol: 'wifi.slash' | 'hourglass' | 'exclamationmark.triangle';
  icon: 'cloud_off' | 'hourglass' | 'warning';
}

/** Only what changes how the map should be read. A live feed says nothing. */
export function noticeOf(feed: Feed | null, trouble: Trouble): Notice | null {
  if (trouble === 'offline') {
    return { text: 'Can’t reach the server', symbol: 'wifi.slash', icon: 'cloud_off' };
  }
  switch (feed?.state) {
    case 'exhausted':
      return { text: 'Live data is used up for today', symbol: 'hourglass', icon: 'hourglass' };
    case 'down':
      return {
        text: 'Live data is not answering',
        symbol: 'exclamationmark.triangle',
        icon: 'warning',
      };
    default:
      return null;
  }
}
