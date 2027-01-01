# Planetime server

The API behind the Planetime apps: live aircraft, routes, photos, logos and map files. It also serves the
web version of the app and passes the apps' telemetry on. The contract is [docs/API.md](../docs/API.md);
where the data comes from and under which terms is [docs/DATA-SOURCES.md](../docs/DATA-SOURCES.md).

ASP.NET Core on .NET 11, one process, no database. It writes only below `DATA_DIR`.

## Run it

```sh
mise install                                                  # once: the pinned .NET SDK
PLANETIME_REPLAY=1 dotnet run --project src/Planetime.Server  # a simulated sky over Cincinnati
dotnet run --project src/Planetime.Server                     # the real one
dotnet test --solution Planetime.slnx
```

Development listens on `http://0.0.0.0:5240`, so a phone on the same network can reach it, and needs no
sign-in. **Use the simulated sky for app work**: adsb.lol allows 500 requests a day for everyone behind one
address. Routes, photos and logos are real in both.

`PLANETIME_REPLAY` also takes `slowed`, `exhausted` or `down`, to see how the app looks in each state of the
feed. It works in Development only.

## How it spends requests

- Nothing is asked unless somebody is looking at the map.
- A viewport becomes a circle of 50, 100, 175 or 250 nm on a coarse grid, so neighbors share one. A
  viewport inside a circle that is still fresh costs nothing, and callers who want the same circle wait for
  the same request. A viewport too big for 250 nm gets the 250 nm in its middle.
- The time between two looks at the same circle grows as the day's allowance shrinks:

  | Left of the day | Above 50% | 25–50% | 10–25% | Below 10% | Last 5% |
  | --- | --- | --- | --- | --- | --- |
  | Time between looks | 8 s (5 s with a key) | ×1.5 | ×4 | ×15 | none: kept for searches |

- The source's `x-ratelimit-*` headers decide, not our own count: other programs behind the same address
  spend from the same allowance.
- When a source fails, the last good sky is served with its age, and tries get rarer: 5 s up to 5 minutes.

## Configuration

Any setting works in `appsettings.json` or as an environment variable with `__` for each level, for example
`Auth__Mode=Oidc`.

| Setting | Default | |
| --- | --- | --- |
| `Auth:Mode` | **none: must be set** | `Oidc`, or `None` to let in everyone who can reach the server |
| `Auth:Authority` | | The issuer, e.g. `https://auth.example.com/application/o/planetime/` |
| `Auth:ClientId` | | The public client all the apps sign in as |
| `Auth:Audience` | the client id | Who an access token must be for; several with spaces |
| `Auth:Scopes` | `openid profile email offline_access` | What the apps ask for |
| `Auth:RequiredGroup` | | Lets in only members of this group; several with commas, and one of them is enough |
| `Auth:GroupsClaim` | `groups` | Where the token lists them |
| `Server:PublicUrl` | from each request | The address people use, e.g. `https://planetime.example.com` |
| `Server:Contact` | | Added to the User-Agent sent to data sources. Nothing is sent unless it is set |
| `DATA_DIR` | `/data` | |
| `Feeds:Sources:0:ApiKey` | | An adsb.lol feeder key: 7,200 requests a day instead of 500 |
| `AeroApi:ApiKey` | | Turns on flight plans, gates and tracks from takeoff |
| `AeroApi:MonthlyBudgetUsd` | `5` | Spending stops here each calendar month (UTC) |
| `Map:TilesUrl`, `Map:MaxZoom`, `Map:Attribution` | OpenFreeMap, `14` | Any tiles in the OpenMapTiles schema |
| `Photos:Enabled`, `Photos:CacheMegabytes` | `true`, `500` | |
| `Logos:UrlTemplate` | kiwi.com | With `{iata}` or `{icao}`; empty turns logos off |
| `Web:ConnectTo:0` … | | Further origins the web app may connect to; see below |
| `OTEL_EXPORTER_OTLP_ENDPOINT` and the other `OTEL_*` | | See [Telemetry](#telemetry) |

### Sign-in with authentik

Make one provider of type OAuth2/OpenID for all the apps: a **public** client with the redirect URIs
`planetime://signed-in` and `https://<host>/signed-in`, a signing key (without one authentik signs with the
client secret, which this server refuses), and the `offline_access` scope so that people stay signed in. The
issuer is `https://<authentik>/application/o/<slug>/`, with the slash at the end.

Any other OpenID Connect provider works if its access tokens are JWTs. If its token endpoint is on another
host than its issuer (Google's is), name that host in `Web:ConnectTo`, or the web app's security policy
blocks the sign-in.

### A second source of positions

Sources are tried in order: the next one answers when the one before fails or has used up its day. Only
adsb.lol is on. [adsb.fi](https://github.com/adsbfi/opendata) needs nothing but configuration; its terms allow
personal, non-commercial use only and one request a second:

```json
{
  "Feeds": {
    "Sources": [
      { "Name": "adsb.lol", "…": "as in appsettings.json" },
      {
        "Name": "adsb.fi",
        "Enabled": true,
        "BaseUrl": "https://opendata.adsb.fi/api",
        "PointPath": "v3/lat/{lat}/lon/{lon}/dist/{radius}",
        "RequestsPerDay": 0,
        "MinIntervalMs": 1100,
        "MaxRadiusNm": 250,
        "Attribution": { "Text": "adsb.fi", "Detail": "Live positions", "Url": "https://adsb.fi/" }
      }
    ]
  }
}
```

`RequestsPerDay: 0` means no daily limit. As environment variables that is `Feeds__Sources__1__Name=adsb.fi` and
so on; the first source then stays as it is.

### AeroAPI

It is asked only when somebody opens a flight: $0.005 for the plan, kept for 5 minutes, and $0.012 once per
flight for its track. The ledger in `DATA_DIR/aeroapi/ledger.json` counts before each request and stops at the
budget. If that file can't be read or written, nothing is spent. Nothing FlightAware says is written to disk.

## Telemetry

Off until `OTEL_EXPORTER_OTLP_ENDPOINT` names a collector. Then the server sends its own traces, metrics and
logs there and passes the apps' on from `POST /api/v1/telemetry/{traces|logs}`.
[docs/TELEMETRY.md](../docs/TELEMETRY.md) has the settings and what must never be recorded.

- `Telemetry/Privacy.cs` lists the attributes that may leave. Everything else is dropped on the way out, so an
  attribute that a library adds one day stays here. A log line with a value that isn't listed goes out as its
  template, and an exception as its type and stack, without its message.
- The apps' telemetry always goes out over HTTP. With `OTEL_EXPORTER_OTLP_PROTOCOL=grpc`, the address has to take
  both.

| Metric | |
| --- | --- |
| `planetime.feed.requests` | Requests for positions, by source, kind and outcome |
| `planetime.feed.age` | How old the sky was that somebody was shown, by state of the feed |
| `planetime.feed.allowance`, `planetime.feed.allowance.limit` | What is left of the source's day, and the whole of it |
| `planetime.aeroapi.requests` | By kind and outcome; `budget` and `pace` are the ones that were not sent |
| `planetime.aeroapi.spend`, `planetime.aeroapi.budget` | This month, in USD |
| `planetime.cache.lookups` | Hits and misses for routes, photos and plans |
| `planetime.telemetry.relayed` | The apps' telemetry, by signal and outcome |

## The web app

The server serves `src/Planetime.Server/wwwroot` on its own origin when there is an `index.html` in it, and is
the API alone when there isn't. The directory is not in git. Build it from `app/`:

```sh
bun run web:export
```

`dotnet run`, `dotnet publish` and the Docker build all pick it up. Files below `/_expo/` and `/assets/` are kept
by browsers for a year, so only files with a hash in their names may go there.

## Docker

```sh
docker build -t planetime server/
docker run --read-only --user 1000:1000 -p 8000:8000 -v planetime-data:/data -e Auth__Mode=None planetime
```

It listens on 8000, as user 1000, with a read-only root filesystem. `/healthz` says the process is up,
`/readyz` that `/data` can be written. It trusts `X-Forwarded-*`, so it must only be reachable through a proxy
that sets them.

## Generated files

| Files | Made by |
| --- | --- |
| `Reference/Data/airports`, `runways`, `airlines` | `tools/reference/build.py`, from OurAirports and VRS standing data |
| `Reference/Data/types.tsv`, `countries.tsv` | By hand |
| `Feeds/Replay/sky.json.gz` | `tools/replay/build.py`, from one recorded adsb.lol answer (ODbL 1.0) |
| `Assets/map/glyphs` | `tools/glyphs/build.mjs`, from [Inter](https://github.com/rsms/inter) (`OFL.txt`) |
| `Assets/map/style-*.json`, `Assets/map/sprites` | `tools/map` at the root of the repository |
