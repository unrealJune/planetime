import Constants from 'expo-constants';
import { getRandomBytes } from 'expo-crypto';
import { AppState, Platform } from 'react-native';

import {
  type Attributes,
  describeError,
  type LogEntry,
  logsBody,
  scrub,
  type Severity,
  type SpanRecord,
  type Telemetry,
  tracesBody,
} from '@/core/otlp';

import { storage } from './storage';

/**
 * Traces and logs, sent to the server the app already uses. Read docs/TELEMETRY.md before adding to
 * it: what somebody is looking at must never be in here.
 */

const launchedAt = Date.now();
const QUEUE = 'telemetry.queue';
const DEVICE = 'telemetry.device';
const LAST_RUN = 'telemetry.run';
const MOST_KEPT = 500;
const MOST_SENT = 200;
const SEND_EVERY_MS = 15_000;
const LONGEST_WAIT_MS = 5 * 60_000;

const id = (bytes: number) =>
  Array.from(getRandomBytes(bytes), (b) => b.toString(16).padStart(2, '0')).join('');

const runId = id(8);

function deviceId(): string {
  const known = storage.get(DEVICE);
  if (known) return known;
  const made = id(8);
  storage.set(DEVICE, made);
  return made;
}

const resource: Attributes = {
  'service.name': 'planetime-app',
  'service.version': Constants.expoConfig?.version,
  'os.name': Platform.OS,
  'os.version': Platform.OS === 'web' ? undefined : String(Platform.Version),
  'device.id': deviceId(),
  'deployment.environment': __DEV__ ? 'development' : 'production',
};

/** Posts one body to the server's relay and says how it answered. */
export type Post = (signal: 'traces' | 'logs', body: string) => Promise<number>;

let queue: Telemetry[] = [];
let post: Post | null = null;
let sending = false;
let wait = SEND_EVERY_MS;
let timer: ReturnType<typeof setTimeout> | undefined;

function add(record: Telemetry) {
  record.attributes = { 'app.run_id': runId, ...record.attributes };
  queue.push(record);
  if (queue.length > MOST_KEPT) queue = queue.slice(-MOST_KEPT);
  schedule();
}

function keep() {
  if (queue.length) storage.set(QUEUE, JSON.stringify(queue));
  else storage.remove(QUEUE);
}

function schedule() {
  if (timer || !post || !queue.length) return;
  timer = setTimeout(() => {
    timer = undefined;
    void flush();
  }, wait);
}

/** True when these are done with, whether the collector took them or never will. */
async function deliver(signal: 'traces' | 'logs', body: string): Promise<boolean> {
  const status = await post!(signal, body);
  return status < 500 && status !== 401 && status !== 408 && status !== 429;
}

export async function flush(): Promise<void> {
  if (sending || !post || !queue.length) return;
  sending = true;
  const batch = queue.slice(0, MOST_SENT);
  const spans = batch.filter((r): r is SpanRecord => r.kind === 'span');
  const logs = batch.filter((r): r is LogEntry => r.kind === 'log');
  const done = new Set<Telemetry>();
  try {
    if (spans.length && (await deliver('traces', tracesBody(resource, spans))))
      spans.forEach((s) => done.add(s));
    if (logs.length && (await deliver('logs', logsBody(resource, logs))))
      logs.forEach((l) => done.add(l));
  } catch {
    // Offline. They stay in the queue.
  }
  queue = queue.filter((r) => !done.has(r));
  wait = done.size === batch.length ? SEND_EVERY_MS : Math.min(wait * 2, LONGEST_WAIT_MS);
  sending = false;
  keep();
  schedule();
}

/** Where to send, once connected to a server that has telemetry on. Null stops sending. */
export function sendTelemetryTo(next: Post | null) {
  post = next;
  wait = SEND_EVERY_MS;
  clearTimeout(timer);
  timer = undefined;
  schedule();
}

/** For a server with no collector: nothing is recorded for it, and nothing kept. */
export function dropTelemetry() {
  sendTelemetryTo(null);
  queue = [];
  keep();
}

export interface Span {
  readonly traceId: string;
  readonly spanId: string;
  set(attributes: Attributes): void;
  /** Later calls do nothing. */
  end(error?: unknown): void;
}

export function startSpan(
  name: string,
  attributes: Attributes = {},
  options: { parent?: Span; request?: boolean; start?: number } = {}
): Span {
  const record: SpanRecord = {
    kind: 'span',
    traceId: options.parent?.traceId ?? id(16),
    spanId: id(8),
    parentId: options.parent?.spanId,
    name,
    request: options.request,
    start: options.start ?? Date.now(),
    end: 0,
    attributes: { ...attributes },
  };
  return {
    traceId: record.traceId,
    spanId: record.spanId,
    set: (more) => void Object.assign(record.attributes, more),
    end(error) {
      if (record.end) return;
      record.end = Date.now();
      if (error !== undefined) {
        const { type, message } = describeError(error);
        record.attributes['error.type'] = type;
        record.error = message;
      }
      add(record);
    },
  };
}

export function log(severity: Severity, body: string, attributes: Attributes = {}) {
  add({ kind: 'log', at: Date.now(), severity, body: scrub(body), attributes });
}

export function logError(error: unknown, attributes: Attributes = {}) {
  const { type, message, stack } = describeError(error);
  add({
    kind: 'log',
    at: Date.now(),
    severity: 'error',
    body: 'error',
    attributes: {
      'exception.type': type,
      'exception.message': message,
      'exception.stacktrace': stack,
      ...attributes,
    },
  });
}

const once = new Set<string>();

/** How long after launch something first happened. Only the first call in a run counts. */
export function sinceLaunch(name: string, attributes: Attributes = {}) {
  if (once.has(name)) return;
  once.add(name);
  startSpan(name, attributes, { start: launchedAt }).end();
}

const HANG_MS = 1000;

/** Reports when the app stopped drawing for a while. Only in front: in the background it should. */
function watchForHangs() {
  let last = 0;
  const frame = () => {
    const now = Date.now();
    if (last && now - last > HANG_MS && AppState.currentState === 'active')
      startSpan('ui.hang', {}, { start: last }).end();
    last = now;
    handle = requestAnimationFrame(frame);
  };
  let handle = requestAnimationFrame(frame);
  AppState.addEventListener('change', (state) => {
    cancelAnimationFrame(handle);
    last = 0;
    if (state === 'active') handle = requestAnimationFrame(frame);
  });
}

function watchForErrors() {
  if (Platform.OS === 'web') {
    window.addEventListener('error', (e) => logError(e.error ?? e.message, { fatal: false }));
    window.addEventListener('unhandledrejection', (e) => logError(e.reason, { fatal: false }));
    return;
  }
  const before = ErrorUtils.getGlobalHandler();
  ErrorUtils.setGlobalHandler((error: unknown, fatal?: boolean) => {
    logError(error, { fatal: fatal ?? false });
    // The app may be about to close.
    keep();
    before(error, fatal);
  });
}

/** Once, at launch. */
export function startTelemetry() {
  try {
    queue = [...(JSON.parse(storage.get(QUEUE) ?? '[]') as Telemetry[]), ...queue];
  } catch {
    storage.remove(QUEUE);
  }
  const last = storage.get(LAST_RUN);
  if (last) log('info', 'app.previous_run', { last_state: last });
  storage.set(LAST_RUN, AppState.currentState ?? 'unknown');
  AppState.addEventListener('change', (state) => {
    storage.set(LAST_RUN, state);
    if (state !== 'active') {
      keep();
      void flush();
    }
  });
  watchForErrors();
  watchForHangs();
}
