import * as AuthSession from 'expo-auth-session';

import type { Ask, Grant } from './signInFlow';
import { storage } from './storage';

const PENDING = 'planetime.sign-in';
const PATH = '/signed-in';
const LOCK = 'planetime.session';

interface Pending extends Omit<Grant, 'code'> {
  state: string;
}

/**
 * The browser's own storage, so that the next visit is still signed in. A script on this page could
 * read it, which is why the server's security policy lets no script run here but the app's own.
 */
export const vault = {
  get: async (key: string) => storage.get(key),
  set: async (key: string, value: string) => storage.set(key, value),
  remove: async (key: string) => storage.remove(key),
};

/**
 * Leaves for the sign-in page. A pop-up would save a reload, but browsers block them, phones turn them
 * into tabs, and an identity provider may cut a pop-up off from the page that opened it.
 */
export async function askForCode({ issuer, clientId, scopes, discovery }: Ask): Promise<null> {
  const redirectUri = `${window.location.origin}${PATH}`;
  const request = new AuthSession.AuthRequest({
    clientId,
    scopes,
    redirectUri,
    usePKCE: true,
    responseType: AuthSession.ResponseType.Code,
  });
  const url = await request.makeAuthUrlAsync(discovery);
  const pending: Pending = {
    state: request.state,
    codeVerifier: request.codeVerifier!,
    redirectUri,
    issuer,
    clientId,
    startedAt: Date.now(),
  };
  sessionStorage.setItem(PENDING, JSON.stringify(pending));
  window.location.assign(url);
  // The page is going away: nothing after this should run.
  return new Promise<null>(() => {});
}

async function readReturn(): Promise<Grant | null> {
  if (window.location.pathname !== PATH) return null;
  const answer = new URLSearchParams(window.location.search);
  const raw = sessionStorage.getItem(PENDING);
  sessionStorage.removeItem(PENDING);
  // The code must not stay in the address bar or the history.
  window.history.replaceState(null, '', '/');
  const problem = answer.get('error_description') ?? answer.get('error');
  if (problem) throw new Error(problem);
  const code = answer.get('code');
  if (!code) return null;
  const pending = raw ? (JSON.parse(raw) as Pending) : null;
  if (!pending || pending.state !== answer.get('state')) {
    throw new Error('That sign-in was started somewhere else. Try again.');
  }
  const { state: _, ...rest } = pending;
  return { ...rest, code };
}

let once: Promise<Grant | null> | undefined;
/** A code is good for one exchange, so it is read once however often this is asked. */
export function returned(): Promise<Grant | null> {
  const first = once === undefined;
  once ??= readReturn();
  return first ? once : Promise.resolve(null);
}

/** Providers that replace the refresh token on each use sign out a tab that comes with the old one. */
export async function exclusively<T>(run: () => Promise<T>): Promise<T> {
  return navigator.locks ? navigator.locks.request(LOCK, run) : run();
}
