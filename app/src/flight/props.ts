import type { Aircraft, Detail } from '@/core/api';
import type { Focus } from '@/sky/SkyScreen';

export interface FlightSheetProps {
  open: boolean;
  aircraft: Aircraft | null;
  detail: Detail | null;
  /** The feed no longer knows this aircraft: it landed, or flew out of range. */
  lost: boolean;
  focus: Focus;
  onRoute: () => void;
  /** The height the sheet covers at its small size. */
  onCovered: (height: number) => void;
  onClose: () => void;
  /** It has finished sliding away. */
  onGone: () => void;
}
