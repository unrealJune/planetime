/**
 * The three requests of OAuth 2 that carry a code or a token. Written out because expo-auth-session drops the slash
 * an endpoint ends in, and authentik has nothing at the address without it.
 */
export interface Tokens {
  accessToken: string;
  refreshToken: string | null;
  /** Milliseconds since 1970. */
  expiresAt: number;
}

/** The provider said no, so asking again with the same code or token is no use. */
export class Refused extends Error {}

const TIMEOUT_MS = 15_000;

// No header that a browser would have to ask permission for first: providers often answer that question wrong.
async function post(endpoint: string, fields: Record<string, string>): Promise<Response> {
  const timeout = new AbortController();
  const timer = setTimeout(() => timeout.abort(), TIMEOUT_MS);
  try {
    return await fetch(endpoint, {
      method: 'POST',
      headers: {
        Accept: 'application/json',
        'Content-Type': 'application/x-www-form-urlencoded',
      },
      body: new URLSearchParams(fields).toString(),
      signal: timeout.signal,
    });
  } finally {
    clearTimeout(timer);
  }
}

interface Answer {
  access_token?: string;
  refresh_token?: string;
  expires_in?: number | string;
  error?: string;
  error_description?: string;
}

async function ask(endpoint: string, fields: Record<string, string>): Promise<Tokens> {
  const response = await post(endpoint, fields);
  const answer = (await response.json().catch(() => null)) as Answer | null;
  if (answer?.error) throw new Refused(answer.error_description ?? answer.error);
  if (!response.ok || !answer?.access_token) {
    throw new Error(`The sign-in service answered ${response.status}.`);
  }
  return {
    accessToken: answer.access_token,
    refreshToken: answer.refresh_token ?? null,
    expiresAt: Date.now() + (Number(answer.expires_in) || 300) * 1000,
  };
}

export const redeemCode = (
  endpoint: string,
  grant: { clientId: string; code: string; codeVerifier: string; redirectUri: string }
) =>
  ask(endpoint, {
    grant_type: 'authorization_code',
    client_id: grant.clientId,
    code: grant.code,
    code_verifier: grant.codeVerifier,
    redirect_uri: grant.redirectUri,
  });

export const refreshTokens = (endpoint: string, clientId: string, refreshToken: string) =>
  ask(endpoint, { grant_type: 'refresh_token', client_id: clientId, refresh_token: refreshToken });

export const revokeToken = (endpoint: string, clientId: string, token: string) =>
  post(endpoint, { client_id: clientId, token, token_type_hint: 'refresh_token' });
