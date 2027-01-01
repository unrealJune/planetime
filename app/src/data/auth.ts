import * as AuthSession from 'expo-auth-session';

import type { ServerInfo } from '@/core/api';

import { askForCode, exclusively, type Grant, returned, vault } from './signInFlow';
import { startSpan } from './telemetry';

/**
 * Sign-in with the identity provider the server names (authentik, or any OIDC issuer): authorization
 * code with PKCE, no client secret. Tokens go only to the server they were issued for.
 */
const KEY = 'planetime.session';

interface Stored {
  serverUrl: string;
  issuer: string;
  clientId: string;
  accessToken: string;
  refreshToken: string | null;
  expiresAt: number;
}

export class SignedOut extends Error {
  constructor() {
    super('Signed out');
  }
}

let session: Stored | null | undefined;
let refreshing: Promise<string> | null = null;

async function load(): Promise<Stored | null> {
  if (session === undefined) {
    const raw = await vault.get(KEY);
    session = raw ? (JSON.parse(raw) as Stored) : null;
  }
  return session;
}

async function save(next: Stored | null) {
  session = next;
  if (next) await vault.set(KEY, JSON.stringify(next));
  else await vault.remove(KEY);
}

function stored(
  serverUrl: string,
  issuer: string,
  clientId: string,
  t: AuthSession.TokenResponse,
  oldRefresh: string | null = null
): Stored {
  return {
    serverUrl,
    issuer,
    clientId,
    accessToken: t.accessToken,
    refreshToken: t.refreshToken ?? oldRefresh,
    expiresAt: (t.issuedAt + (t.expiresIn ?? 300)) * 1000,
  };
}

async function redeem(serverUrl: string, grant: Grant) {
  const { issuer, clientId, code, codeVerifier, redirectUri } = grant;
  const discovery = await AuthSession.fetchDiscoveryAsync(issuer);
  const tokens = await AuthSession.exchangeCodeAsync(
    { clientId, code, redirectUri, extraParams: { code_verifier: codeVerifier } },
    discovery
  );
  await save(stored(serverUrl, issuer, clientId, tokens));
}

/** Throws with words fit to show when a sign-in has just come back and did not work out. */
export async function hasSession(serverUrl: string): Promise<boolean> {
  const grant = await returned();
  if (grant) {
    const span = startSpan('auth.sign_in', {}, { start: grant.startedAt });
    try {
      await redeem(serverUrl, grant);
      span.set({ outcome: 'signed_in' });
      span.end();
    } catch (error) {
      span.end(error);
      throw error;
    }
  }
  const s = await load();
  return s?.serverUrl === serverUrl && (s.expiresAt > Date.now() || s.refreshToken != null);
}

/** Resolves false when the person closed the sign-in page. */
export async function signIn(serverUrl: string, auth: ServerInfo['auth']): Promise<boolean> {
  if (!auth.issuer || !auth.clientId) throw new Error('The server did not say where to sign in.');
  const { issuer, clientId, scopes } = auth;
  const discovery = await AuthSession.fetchDiscoveryAsync(issuer);
  const grant = await askForCode({ issuer, clientId, scopes, discovery });
  if (!grant) return false;
  await redeem(serverUrl, grant);
  return true;
}

export async function signOut() {
  const s = await load();
  await save(null);
  if (!s?.refreshToken) return;
  // Best effort: signed out here either way.
  try {
    const discovery = await AuthSession.fetchDiscoveryAsync(s.issuer);
    await AuthSession.revokeAsync({ token: s.refreshToken, clientId: s.clientId }, discovery);
  } catch {}
}

/** A token good for at least another minute. Concurrent callers share one refresh. */
export async function accessToken(serverUrl: string, force = false): Promise<string> {
  const s = await load();
  if (!s || s.serverUrl !== serverUrl) throw new SignedOut();
  if (!force && s.expiresAt - Date.now() > 60_000) return s.accessToken;
  refreshing ??= exclusively(() => refresh(s)).finally(() => (refreshing = null));
  return refreshing;
}

async function refresh(old: Stored): Promise<string> {
  // Another tab may have done it while this one waited its turn.
  session = undefined;
  const s = await load();
  if (!s || s.serverUrl !== old.serverUrl) throw new SignedOut();
  if (s.accessToken !== old.accessToken && s.expiresAt - Date.now() > 60_000) return s.accessToken;
  if (!s.refreshToken) {
    await save(null);
    throw new SignedOut();
  }
  const discovery = await AuthSession.fetchDiscoveryAsync(s.issuer);
  try {
    const tokens = await AuthSession.refreshAsync(
      { clientId: s.clientId, refreshToken: s.refreshToken },
      discovery
    );
    await save(stored(s.serverUrl, s.issuer, s.clientId, tokens, s.refreshToken));
    return tokens.accessToken;
  } catch (error) {
    // The provider refused the token: that is a sign-out. No network is not.
    if (error instanceof AuthSession.TokenError) {
      await save(null);
      throw new SignedOut();
    }
    throw error;
  }
}
