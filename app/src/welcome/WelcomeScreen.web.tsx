import { textBoard } from '@/core/flipdot';
import { FlipBoard } from '@/web/FlipBoard';

import { useWelcome } from './useWelcome';

const NAME = textBoard('Planetime');

/** Sign-in, or a server that doesn't answer. There is no server to choose: this page came from it. */
export function WelcomeScreen() {
  const w = useWelcome();
  const signingIn = w.step === 'sign-in';
  return (
    <main className="pt welcome" data-theme="shore">
      <FlipBoard board={NAME} label="Planetime" theme="shore" />
      <p>
        {signingIn
          ? `Every aircraft overhead, live. Sign in with ${w.provider ?? 'your account'} to begin.`
          : 'The server isn’t answering. It may be restarting.'}
      </p>
      <button
        type="button"
        className="prominent"
        disabled={w.busy}
        onClick={signingIn ? w.signIn : () => w.connect()}
      >
        {signingIn ? 'Sign in' : 'Try again'}
      </button>
      <p className="problem" role="alert">
        {signingIn || w.busy ? w.error : null}
      </p>
    </main>
  );
}
