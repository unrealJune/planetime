# Planetime server

The API behind the Planetime apps: live aircraft, routes, photos, liveries, logos and map files. It also serves the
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
sign-in. **Use the simulated sky for app work**: adsb.fi allows one request a second for everyone behind one
address. Routes, photos and logos are real in both.

`PLANETIME_REPLAY` also takes `slowed`, `exhausted` or `down`, to see how the app looks in each state of the
feed. It works in Development only.

## How it spends requests

- Whoever looks goes first. A place on the map, or an aircraft that somebody opens, is asked about before the answer
  when it is due.
- What is left keeps the busy parts of the world in memory (`Feeds/World.cs`), around the clock: one request every 1.5 s,
  and each place every 2 minutes at most where people have looked in the last 10, else every 5. It stops for 5 minutes
  when a source refuses or fails. It is off in the simulated sky and with any source that has a daily limit, and leaves the
  area of the SWIM service to that.
- Aircraft that nobody has reported for a minute are shown where they should be by now (`Feeds/Estimates.cs`), for half an
  hour at most. Who isn't where they should be, when that place is asked about, is gone.
- A viewport becomes a circle of 50, 100, 175 or 250 nm on a coarse grid, so neighbors share one. A
  viewport inside a circle that is still fresh costs nothing, and callers who want the same circle wait for
  the same request. A viewport too big for 250 nm comes in pieces, the middle first. With a daily limit it gets the 250 nm
  in its middle.
- The time between two looks at the same circle grows as the day's allowance shrinks:

  | Left of the day | Above 50% | 25–50% | 10–25% | Below 10% | Last 5% |
  | --- | --- | --- | --- | --- | --- |
  | Time between looks | 8 s (5 s with a key) | ×1.5 | ×4 | ×15 | none: kept for searches |

- The source's `x-ratelimit-*` headers decide, not our own count: other programs behind the same address
  spend from the same allowance.
- When a source fails, estimates go on from the last good sky, which is served with its age. Tries get rarer: 5 s up to 5
  minutes.
- How busy each place was and who was flying there is in `DATA_DIR/world.json.gz`, so that a restart doesn't begin with
  nothing. It doesn't say where anybody looked.

## How it learns

`Ways/` keeps how airline flights usually get from one airport to another, so that a flight can be drawn and guessed without
asking anybody. [What is kept and what isn't](../docs/DATA-SOURCES.md#usual-ways) is a rule, not a detail.

- `Learner` takes flights that are over from the store every minute, and asks the SWIM service every 4 minutes who has landed
  there. A flight over the border is put together from both sides.
- `Flown` reads one: between which airports it was, and whether it is an example for others. Who circled, turned back or was
  seen for less than a quarter isn't.
- `KnownWays` puts flights on the same way together, and finds the way that an aircraft is on. Two flights make a way.
- `WaysFile` writes all of it to `DATA_DIR/ways.gz` every hour and when the server stops. With 40,000 pairs of airports that
  is 6 MB, and 25 MB in memory. It never grows beyond 120,000 lines.
- `Corridors` keeps where airliners fly at all, as places with a direction, and follows them from any of these to an
  airport. `CorridorLines` strings them together for the map, and `CorridorMap` hands out what is in view. With as many as it
  ever keeps, 300,000 places, that is 8 MB in memory and 2 MB in `DATA_DIR/corridors.gz`.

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
| `Swim:Url` | | The service in [swim/](../swim/README.md), for positions, plans and times over the United States |
| `Swim:Only` | `true` | Ask nobody else for positions and routes. With `false`, the sources above show the rest of the world, and stand in when it fails |
| `Feeds:World:Enabled` | `true` | Keep the busy parts of the world in memory |
| `Feeds:World:IntervalMs` | `1500` | At least this long between two requests for that |
| `Feeds:World:MinutesAfterLook` | `0` | Stop this long after somebody last looked. 0 goes on when nobody does |
| `Map:TilesUrl`, `Map:MaxZoom`, `Map:Attribution` | OpenFreeMap, `14` | Any tiles in the OpenMapTiles schema |
| `Photos:Enabled`, `Photos:CacheMegabytes` | `true`, `500` | |
| `Liveries:Enabled`, `Liveries:CacheMegabytes` | `true`, `200` | Drawings of single aircraft from everylivery.com |
| `Routes:Learn` | `true` | Write down which ways and air corridors airline flights take, and use them |
| `OpenSky:Enabled` | `false` | Where a flight was before this server saw it, from OpenSky. Read [who may use it](../docs/DATA-SOURCES.md#the-opensky-network) first |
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

### Other sources of positions

Sources are tried in order: the next one answers when the one before fails, has used up its day or does not cover the
place. Only [adsb.fi](https://github.com/adsbfi/opendata) is on. Any other that answers in readsb's JSON needs nothing but
configuration:

```json
{
  "Feeds": {
    "Sources": [
      { "Name": "adsb.fi", "…": "as in appsettings.json" },
      {
        "Name": "My receiver",
        "BaseUrl": "https://receiver.example.com/v2",
        "PointPath": "point/{lat}/{lon}/{radius}",
        "CallsignPath": "callsign/{callsign}",
        "ApiKey": "",
        "ApiKeyHeader": "x-api-key",
        "RequestsPerDay": 0,
        "MinIntervalMs": 1000,
        "MaxRadiusNm": 250,
        "Attribution": { "Text": "My receiver", "Detail": "Live positions", "Url": "https://receiver.example.com/" }
      }
    ]
  }
}
```

`RequestsPerDay: 0` means no daily limit. As environment variables that is `Feeds__Sources__1__Name` and so on; the first
source then stays as it is.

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
| `planetime.swim.messages`, `planetime.swim.bytes` | What came from each of the FAA's feeds |
| `planetime.swim.age` | Seconds since each of them last said something: the one to watch |
| `planetime.swim.aircraft`, `planetime.swim.broken` | Aircraft it knows of, and messages it couldn't read |
| `planetime.cache.lookups` | Hits and misses for routes, photos and liveries |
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
