import { Redirect } from 'expo-router';

import { useSession } from '@/data/session';

/**
 * To whichever of the two screens is open to this person. The other one is guarded, and a redirect to a
 * guarded screen goes nowhere and leaves an empty page.
 */
export function Onward() {
  const { state } = useSession();
  return <Redirect href={state.at === 'ready' ? '/' : '/welcome'} />;
}
