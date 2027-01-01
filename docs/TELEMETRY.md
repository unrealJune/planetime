# Telemetry

Traces, metrics and logs, in OpenTelemetry. All of it is **off until `OTEL_EXPORTER_OTLP_ENDPOINT` is set on
the server**, and it goes only to the collector named there.

```
iPhone, Android, web  --OTLP JSON, signed in-->  Planetime server  --OTLP-->  your collector
```

The apps do not know the collector's address and have no setting for it. They ask `/api/v1/info` whether
telemetry is on, and post to the server they already use (`API.md`, "telemetry"). So the address is in one
environment variable on one machine, and not in an app package, the web app's public files or this
repository.

## Settings

The server reads OpenTelemetry's own variables.

| Variable                      |                                                                                              |
| ----------------------------- | -------------------------------------------------------------------------------------------- |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | The collector's base address, such as `https://otlp.example.com`. Unset: no telemetry.       |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `http/protobuf` (default here) or `grpc`. The apps' telemetry is always passed on over HTTP. |
| `OTEL_EXPORTER_OTLP_HEADERS`  | Sent with every export, such as `authorization=Bearer …`. A secret.                          |
| `OTEL_SERVICE_NAME`           | Default `planetime-server`. The apps are `planetime-app`.                                    |
| `OTEL_RESOURCE_ATTRIBUTES`    | Such as `deployment.environment=production`.                                                 |

## What must never be in it

Where somebody is looking is where they are, or where somebody they care about is flying. So telemetry never
holds:

- a position, a bounding box or a map tile's address;
- a call sign, an aircraft's address, or what was typed into search;
- a token, a key, or who is signed in.

Names and attributes are a route's **pattern** (`/api/v1/aircraft/{hex}`), a count, a duration, a status or
one of a fixed set of words. Addresses inside error messages are cut out. There are tests for this on both
sides; a new attribute needs to pass them, not get an exception from them.

## What the apps record

Resource: `service.name=planetime-app`, `service.version`, `os.name` (`ios`, `android`, `web`),
`os.version`, `device.id` (random, made at first launch, not tied to an account) and `app.run_id` (one per
launch).

| Span or log              | Says                                                                           |
| ------------------------ | ------------------------------------------------------------------------------ |
| `app.start`              | Launch until the first screen, and which screen it was.                        |
| `app.previous_run` (log) | How the last run ended. `last_state=active` means it was stopped while in use. |
| `sky.first_aircraft`     | Launch until aircraft are on the map.                                          |
| `api.<call>`             | One request: pattern, status, duration. The server's span is its child.        |
| `auth.sign_in`           | `signed_in`, `backed_out` or an error.                                         |
| `ui.hang`                | The app stopped drawing for over a second.                                     |
| `error` (log)            | An uncaught error or a screen that failed, with its stack.                     |
| `map.error` (log)        | What the map engine could not load.                                            |

What could not be sent is kept on the device, up to 500 records, and sent later with its original times.
