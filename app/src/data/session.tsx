import {
  createContext,
  type ReactNode,
  use,
  useCallback,
  useEffect,
  useMemo,
  useState,
} from 'react';

import type { ServerInfo } from '@/core/api';

import { hasSession, signIn, signOut } from './auth';
import { Client, fetchInfo } from './client';
import { settings, useSettings } from './settings';
import { dropTelemetry, sendTelemetryTo, sinceLaunch, startSpan } from './telemetry';

type State =
  | { at: 'starting' }
  | { at: 'server'; error: string | null }
  | { at: 'sign-in'; info: ServerInfo; error?: string }
  | { at: 'ready'; client: Client };

interface Session {
  state: State;
  /** Connects to a server and remembers it. Throws with a message fit to show. */
  connect(serverUrl: string): Promise<void>;
  /** False when the person backed out. */
  signIn(): Promise<boolean>;
  signOut(): Promise<void>;
  /** Back to choosing a server. */
  changeServer(): Promise<void>;
  /** The server turned the token down for good. */
  expired(): void;
  /** The token is fine, but this person may not use the server. */
  refused(): void;
}

const Context = createContext<Session | null>(null);

export function useSession(): Session {
  const session = use(Context);
  if (!session) throw new Error('useSession outside SessionProvider');
  return session;
}

/** The connected client. Only for screens shown when the session is ready. */
export function useClient(): Client {
  const { state } = useSession();
  if (state.at !== 'ready') throw new Error('useClient before the session is ready');
  return state.client;
}

async function open(serverUrl: string): Promise<State> {
  const info = await fetchInfo(serverUrl);
  if (info.auth.mode === 'none') return { at: 'ready', client: new Client(serverUrl, info) };
  try {
    return (await hasSession(serverUrl))
      ? { at: 'ready', client: new Client(serverUrl, info) }
      : { at: 'sign-in', info };
  } catch (e) {
    return { at: 'sign-in', info, error: e instanceof Error ? e.message : 'Sign-in didn’t work.' };
  }
}

export function SessionProvider({ children }: { children: ReactNode }) {
  const { serverUrl } = useSettings();
  const [state, setState] = useState<State>(() =>
    serverUrl ? { at: 'starting' } : { at: 'server', error: null }
  );

  useEffect(() => {
    if (!serverUrl) return;
    let live = true;
    open(serverUrl).then(
      (next) => live && setState(next),
      () => live && setState({ at: 'server', error: 'Can’t reach the server.' })
    );
    return () => {
      live = false;
    };
    // Only at launch: connect() sets the state itself when the address changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (state.at === 'starting') return;
    sinceLaunch('app.start', { screen: state.at });
    if (state.at !== 'ready') sendTelemetryTo(null);
    else if (state.client.info.features.telemetry) sendTelemetryTo(state.client.post);
    else dropTelemetry();
  }, [state]);

  const connect = useCallback(async (url: string) => {
    const next = await open(url);
    settings.set({ serverUrl: url });
    setState(next);
  }, []);

  const value = useMemo<Session>(
    () => ({
      state,
      connect,
      async signIn() {
        if (state.at !== 'sign-in') return false;
        const url = settings.get().serverUrl!;
        const span = startSpan('auth.sign_in');
        try {
          const signedIn = await signIn(url, state.info.auth);
          span.set({ outcome: signedIn ? 'signed_in' : 'backed_out' });
          span.end();
          if (!signedIn) return false;
        } catch (error) {
          span.end(error);
          throw error;
        }
        setState({ at: 'ready', client: new Client(url, state.info) });
        return true;
      },
      async signOut() {
        await signOut();
        if (state.at === 'ready') setState({ at: 'sign-in', info: state.client.info });
      },
      async changeServer() {
        await signOut();
        setState({ at: 'server', error: null });
      },
      expired() {
        if (state.at === 'ready') setState({ at: 'sign-in', info: state.client.info });
      },
      refused() {
        if (state.at !== 'ready') return;
        void signOut();
        setState({
          at: 'sign-in',
          info: state.client.info,
          error: 'Your account doesn’t have access to this server.',
        });
      },
    }),
    [state, connect]
  );
  return <Context value={value}>{children}</Context>;
}
