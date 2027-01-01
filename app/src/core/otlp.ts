/**
 * OpenTelemetry's OTLP/HTTP JSON, written by hand: the JavaScript SDK assumes a browser or Node and
 * does not behave in Hermes, and this is all of it that the app needs.
 */

export type Attributes = Record<string, string | number | boolean | null | undefined>;
export type Severity = 'info' | 'warn' | 'error';

export interface SpanRecord {
  kind: 'span';
  traceId: string;
  spanId: string;
  parentId?: string;
  name: string;
  /** A request to the server, rather than work in the app. */
  request?: boolean;
  start: number;
  end: number;
  attributes: Attributes;
  error?: string;
}

export interface LogEntry {
  kind: 'log';
  at: number;
  severity: Severity;
  body: string;
  attributes: Attributes;
}

export type Telemetry = SpanRecord | LogEntry;

const SEVERITY: Record<Severity, number> = { info: 9, warn: 13, error: 17 };
const SCOPE = { name: 'planetime-app' };

/** As text, because nanoseconds since 1970 do not fit a number. */
const nanos = (ms: number) => (Number.isFinite(ms) ? `${Math.round(ms)}000000` : '0');

function value(v: string | number | boolean) {
  if (typeof v === 'string') return { stringValue: v };
  if (typeof v === 'boolean') return { boolValue: v };
  if (!Number.isFinite(v)) return { stringValue: String(v) };
  return Number.isSafeInteger(v) ? { intValue: String(v) } : { doubleValue: v };
}

const pairs = (attributes: Attributes) =>
  Object.entries(attributes).flatMap(([key, v]) => (v == null ? [] : [{ key, value: value(v) }]));

export function tracesBody(resource: Attributes, spans: readonly SpanRecord[]): string {
  return JSON.stringify({
    resourceSpans: [
      {
        resource: { attributes: pairs(resource) },
        scopeSpans: [
          {
            scope: SCOPE,
            spans: spans.map((s) => ({
              traceId: s.traceId,
              spanId: s.spanId,
              ...(s.parentId && { parentSpanId: s.parentId }),
              name: s.name,
              kind: s.request ? 3 : 1,
              startTimeUnixNano: nanos(s.start),
              endTimeUnixNano: nanos(s.end),
              attributes: pairs(s.attributes),
              status: s.error == null ? {} : { code: 2, message: s.error },
            })),
          },
        ],
      },
    ],
  });
}

export function logsBody(resource: Attributes, logs: readonly LogEntry[]): string {
  return JSON.stringify({
    resourceLogs: [
      {
        resource: { attributes: pairs(resource) },
        scopeLogs: [
          {
            scope: SCOPE,
            logRecords: logs.map((l) => ({
              timeUnixNano: nanos(l.at),
              severityNumber: SEVERITY[l.severity],
              severityText: l.severity.toUpperCase(),
              body: { stringValue: l.body },
              attributes: pairs(l.attributes),
            })),
          },
        ],
      },
    ],
  });
}

/** W3C trace context, so that the server's span becomes this one's child. */
export const traceparent = (span: { traceId: string; spanId: string }) =>
  `00-${span.traceId}-${span.spanId}-01`;

const LONGEST = 4000;

/**
 * Takes out what docs/TELEMETRY.md says must never be sent. Words that come from somewhere else, such
 * as an error's message, can hold an address, and an address here holds a position or a search.
 */
export function scrub(text: string): string {
  return text
    .replace(/\b[a-z][a-z0-9+.-]*:\/\/[^\s"'<>)\]}]+/gi, '[address]')
    .replace(/\/(?:api|map)\/[^\s"'<>)\]}]+/g, '[address]')
    .replace(/\bBearer\s+\S+/gi, '[token]')
    .replace(/\beyJ[\w-]+\.[\w-]+\.[\w-]*/g, '[token]')
    .replace(/-?\d{1,3}\.\d{3,}/g, '[number]')
    .slice(0, LONGEST);
}

/** What went wrong, in words that are safe to send. */
export function describeError(error: unknown): { type: string; message: string; stack?: string } {
  if (!(error instanceof Error)) return { type: 'unknown', message: scrub(String(error)) };
  return {
    type: error.name,
    message: scrub(error.message),
    stack: error.stack && scrub(error.stack),
  };
}
