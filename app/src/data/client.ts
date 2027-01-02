import type { Corridors, Detail, Livery, Photo, SearchResults, ServerInfo, Sky } from '@/core/api';
import type { Bounds } from '@/core/geo';
import { traceparent } from '@/core/otlp';

import { accessToken } from './auth';
import { type Post, startSpan } from './telemetry';

export class HttpError extends Error {
  constructor(
    readonly status: number,
    message: string
  ) {
    super(message);
  }
}

const TIMEOUT_MS = 15_000;

async function send(
  url: string,
  headers: Record<string, string>,
  signal?: AbortSignal,
  body?: string
) {
  const timeout = new AbortController();
  const timer = setTimeout(() => timeout.abort(), TIMEOUT_MS);
  const abort = () => timeout.abort();
  signal?.addEventListener('abort', abort);
  try {
    return await fetch(url, {
      headers: {
        Accept: 'application/json',
        ...(body != null && { 'Content-Type': 'application/json' }),
        ...headers,
      },
      ...(body != null && { method: 'POST', body }),
      signal: timeout.signal,
    });
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', abort);
  }
}

async function read<T>(response: Response): Promise<T> {
  if (response.ok) return (await response.json()) as T;
  const problem = (await response.json().catch(() => null)) as {
    title?: string;
    detail?: string;
  } | null;
  throw new HttpError(
    response.status,
    problem?.detail ?? problem?.title ?? `HTTP ${response.status}`
  );
}

/** "flights.example.com", "http://10.0.2.2:5240/" → an origin, or null. */
export function normalizeServerUrl(text: string): string | null {
  const trimmed = text.trim();
  if (!trimmed) return null;
  try {
    const url = new URL(/^https?:\/\//i.test(trimmed) ? trimmed : `https://${trimmed}`);
    return url.hostname ? `${url.protocol}//${url.host}` : null;
  } catch {
    return null;
  }
}

export async function fetchInfo(serverUrl: string): Promise<ServerInfo> {
  const info = await read<ServerInfo>(await send(`${serverUrl}/api/v1/info`, {}));
  if (!info?.auth?.mode || !info.map) throw new Error('That address is not a Planetime server.');
  return info;
}

/** One server, signed in or open. */
export class Client {
  constructor(
    readonly serverUrl: string,
    readonly info: ServerInfo
  ) {}

  async headers(force = false): Promise<Record<string, string>> {
    if (this.info.auth.mode === 'none') return {};
    return { Authorization: `Bearer ${await accessToken(this.serverUrl, force)}` };
  }

  /** `route` is the path with its values left out, which is all that telemetry may say about it. */
  private async get<T>(
    name: string,
    route: string,
    path: string,
    signal?: AbortSignal
  ): Promise<T> {
    const url = `${this.serverUrl}${path}`;
    const span = startSpan(
      `api.${name}`,
      { 'http.request.method': 'GET', 'http.route': route },
      { request: true }
    );
    try {
      const trace = { traceparent: traceparent(span) };
      let response = await send(url, { ...(await this.headers()), ...trace }, signal);
      // The token may have been revoked or the keys rotated: try once with a new one.
      if (response.status === 401 && this.info.auth.mode === 'oidc') {
        span.set({ retried: true });
        response = await send(url, { ...(await this.headers(true)), ...trace }, signal);
      }
      span.set({ 'http.response.status_code': response.status });
      const answer = await read<T>(response);
      span.end();
      return answer;
    } catch (error) {
      // Moving the map on before the answer came is not a failure, and nor is having no photo.
      if (signal?.aborted) span.set({ outcome: 'superseded' });
      const expected = signal?.aborted || (error instanceof HttpError && error.status === 404);
      span.end(expected ? undefined : error);
      throw error;
    }
  }

  /** Hands telemetry to the server, which knows where it goes. */
  post: Post = async (signal, body) => {
    const url = `${this.serverUrl}/api/v1/telemetry/${signal}`;
    return (await send(url, await this.headers(), undefined, body)).status;
  };

  /** A server that remembers the sky also says all there is in a box, and not only what it has just heard. */
  get remembers() {
    return this.info.features.liveries !== undefined;
  }

  /** `known` is what the server remembers, at once. */
  sky(bounds: Bounds, signal?: AbortSignal, known = false) {
    return this.get<Sky>(
      known ? 'sky_known' : 'sky',
      '/api/v1/aircraft',
      `/api/v1/aircraft?bbox=${bounds.map((v) => v.toFixed(4)).join(',')}${known ? '&known=true' : ''}`,
      signal
    );
  }

  /** Where airliners usually fly. */
  corridors(bounds: Bounds, signal?: AbortSignal) {
    return this.get<Corridors>(
      'corridors',
      '/api/v1/corridors',
      `/api/v1/corridors?bbox=${bounds.map((v) => v.toFixed(2)).join(',')}`,
      signal
    );
  }

  detail(hex: string, signal?: AbortSignal) {
    return this.get<Detail>(
      'detail',
      '/api/v1/aircraft/{hex}',
      `/api/v1/aircraft/${encodeURIComponent(hex)}`,
      signal
    );
  }

  photo = (hex: string, signal?: AbortSignal) => this.picture<Photo>('photo', hex, signal);
  livery = (hex: string, signal?: AbortSignal) => this.picture<Livery>('livery', hex, signal);

  /** Null when there is none. */
  private picture<T>(of: 'photo' | 'livery', hex: string, signal?: AbortSignal) {
    return this.get<T>(
      of,
      `/api/v1/aircraft/{hex}/${of}`,
      `/api/v1/aircraft/${encodeURIComponent(hex)}/${of}`,
      signal
    ).catch((e) => {
      if (e instanceof HttpError && e.status === 404) return null;
      throw e;
    });
  }

  search(query: string, signal?: AbortSignal) {
    return this.get<SearchResults>(
      'search',
      '/api/v1/search',
      `/api/v1/search?q=${encodeURIComponent(query)}`,
      signal
    );
  }

  /** Server paths for images, which need the same header as everything else. */
  url(path: string) {
    return path.startsWith('/') ? `${this.serverUrl}${path}` : path;
  }
}
