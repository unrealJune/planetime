import { redeemCode, Refused, refreshTokens } from './oauth';

// Where authentik has it. Without the last slash there is only a 404, which a browser calls "failed to fetch".
const ENDPOINT = 'https://auth.example.com/application/o/token/';
const grant = {
  clientId: 'app',
  code: 'c',
  codeVerifier: 'v',
  redirectUri: 'https://flights.example.com/signed-in',
};

const answering = (status: number, body: unknown) => {
  const fetch = jest.fn(async (_url: string, _init: RequestInit) => ({
    ok: status < 400,
    status,
    json: async () => {
      if (typeof body === 'string') throw new SyntaxError('not JSON');
      return body;
    },
  }));
  globalThis.fetch = fetch as never;
  return fetch;
};

describe('tokens', () => {
  const real = globalThis.fetch;
  afterEach(() => (globalThis.fetch = real));

  it('asks at exactly the address the provider gave', async () => {
    const fetch = answering(200, { access_token: 'a', refresh_token: 'r', expires_in: 600 });
    const tokens = await redeemCode(ENDPOINT, grant);
    expect(fetch.mock.calls[0][0]).toBe(ENDPOINT);
    expect(tokens).toMatchObject({ accessToken: 'a', refreshToken: 'r' });
    expect(tokens.expiresAt - Date.now()).toBeGreaterThan(590_000);
    const sent = new URLSearchParams(fetch.mock.calls[0][1].body as string);
    expect(Object.fromEntries(sent)).toEqual({
      grant_type: 'authorization_code',
      client_id: 'app',
      code: 'c',
      code_verifier: 'v',
      redirect_uri: 'https://flights.example.com/signed-in',
    });
  });

  it('sends only headers a browser lets through without asking first', async () => {
    const fetch = answering(200, { access_token: 'a' });
    await refreshTokens(ENDPOINT, 'app', 'r');
    expect(fetch.mock.calls[0][1].headers).toEqual({
      Accept: 'application/json',
      'Content-Type': 'application/x-www-form-urlencoded',
    });
  });

  it('tells a refusal from a service that is not there', async () => {
    answering(400, { error: 'invalid_grant', error_description: 'Expired.' });
    await expect(refreshTokens(ENDPOINT, 'app', 'r')).rejects.toEqual(new Refused('Expired.'));
    await expect(refreshTokens(ENDPOINT, 'app', 'r')).rejects.toBeInstanceOf(Refused);
    answering(404, '<html>');
    const missing = refreshTokens(ENDPOINT, 'app', 'r');
    await expect(missing).rejects.toThrow('404');
    await expect(missing).rejects.not.toBeInstanceOf(Refused);
  });
});
