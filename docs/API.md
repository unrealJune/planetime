# Planetime server API, v1

The contract between `server/` (ASP.NET Core) and `app/` (Expo). Change this file first, then the
server and its tests, then the app. Adding a field is safe: clients ignore members they don't know.
Renaming or retyping one means `/api/v2`.

- JSON, camelCase, UTF-8. Absent optional values are `null`, never missing.
- Times are Unix **milliseconds**. Distances nm, altitude ft, ground speed kt, vertical rate ft/min,
  track degrees true. The app converts for display.
- Errors: RFC 9457 `application/problem+json`.
- `GET` only, except telemetry: v1 stores nothing a person wrote.

## Access

| Routes                                                                         | Guard                                                             |
| ------------------------------------------------------------------------------ | ----------------------------------------------------------------- |
| `/healthz`, `/readyz`, `/api/v1/info`, `/.well-known/oauth-protected-resource` | none                                                              |
| `/map/*` (style, glyphs, sprites, airports: public map data only)              | none                                                              |
| `/api/v1/*` (everything else)                                                  | `Authorization: Bearer <access token>` when `Auth:Mode` is `Oidc` |

The server is an OAuth 2.0 **resource server**. It issues no tokens: the app signs in at the upstream
identity provider (authentik, or any OIDC issuer) as a public client with PKCE, and the server validates
the JWT access token's signature, issuer, audience and expiry, plus an optional group. A 401 carries
`WWW-Authenticate: Bearer resource_metadata="<base>/.well-known/oauth-protected-resource"` (RFC 9728).

### Three clients, one way in

The iPhone app, the Android app and the web app are the same public client at the identity provider:
authorization code with PKCE, no secret, and the resulting access token on every API call. They differ
only in the redirect URI, `planetime://signed-in` on a phone and `https://<host>/signed-in` on the web.

The web app is static files that the server itself serves from `wwwroot`, so it is on the API's own
origin and the API needs no CORS. The files are public, since they have to load before anybody can sign
in; they hold no data and no configuration beyond what `/api/v1/info` already tells anyone. There is no
cookie and no session on the server, so a browser request carries authority only when the app adds the
header, and there is nothing for cross-site request forgery to use.

- `GET /` and any path that is not a file, `/api`, `/healthz`, `/readyz` or `/.well-known` answer
  `index.html` with `Cache-Control: no-cache`. An unknown `/api/*` path is a JSON 404, never the page.
- Hashed files under `/_expo/` and `/assets/` are `public, max-age=31536000, immutable`.
- Every page carries `Content-Security-Policy`, `X-Content-Type-Options: nosniff`,
  `Referrer-Policy: no-referrer` and `X-Frame-Options: DENY`. The policy allows scripts from the origin
  only, and `connect-src` names the origin, the identity provider's origin and the tile hosts of the
  configured map. MapLibre needs `worker-src blob:` and `img-src blob: data:`.
- With no `wwwroot/index.html` in the image the server is the API alone, and `/` is a 404.

## `GET /api/v1/info`

What the app needs before sign-in.

```json
{
  "name": "Planetime",
  "version": "0.1.0",
  "auth": {
    "mode": "oidc",
    "issuer": "https://auth.example.com/application/o/planetime/",
    "clientId": "…",
    "scopes": ["openid", "profile", "email", "offline_access"]
  },
  "map": {
    "darkStyleUrl": "https://…/map/style/dark.json",
    "lightStyleUrl": "https://…/map/style/light.json"
  },
  "features": {
    "photos": true,
    "logos": true,
    "flightPlans": true,
    "liveries": true,
    "corridors": true,
    "telemetry": false
  },
  "attribution": [
    {
      "text": "adsb.fi",
      "detail": "Live positions, for personal and non-commercial use",
      "url": "https://adsb.fi/"
    }
  ]
}
```

`auth.mode` is `none` or `oidc`; with `none`, the other auth fields are null/empty.

## `GET /api/v1/aircraft?bbox=west,south,east,north`

Everything airborne or moving in the box. `bbox` may cross the antimeridian (`west > east`).

With `&known=true` the answer comes at once from what the server remembers, without asking any source. An app asks for
both when it arrives somewhere new: it shows what is known, and then what is true.

Without `known`, a place that is due is asked about before the answer, ahead of everything that the server only renews
for later. A view that takes several requests fills from the middle outward, one piece with each answer, and
`refreshAfterMs` is 500 until all of it is there. Until then `estimatedSince` tells what is still a guess.

```json
{
  "now": 1798828818001,
  "refreshAfterMs": 5000,
  "feed": {
    "state": "live",
    "source": "adsb.fi",
    "ageMs": 1200,
    "remainingToday": null,
    "limitToday": null
  },
  "truncated": false,
  "aircraft": [
    {
      "hex": "a44cfd",
      "callsign": "DAL2824",
      "registration": "N3764D",
      "typeCode": "B738",
      "shape": "jet",
      "outline": null,
      "lat": 39.2234,
      "lon": -84.6012,
      "track": 231.0,
      "altitude": 2725,
      "onGround": false,
      "speed": 169,
      "verticalRate": -704,
      "positionAt": 1798828817754,
      "estimatedSince": null,
      "emergency": null,
      "military": false
    }
  ]
}
```

- `estimatedSince` is null for a position that was reported. Otherwise nobody has reported this aircraft since then, and
  the server has flown it on from there: as flights on its route usually go where that is known, else along the air
  corridor that it is in, else straight to its destination, else straight ahead. `positionAt` is then the moment the
  estimate is for, and `lat`, `lon`, `track` and `altitude` are as good as the guess.
- An answer is complete for its box. An aircraft that an app still shows there and that isn't in it has landed or left.
  (Not when `truncated`, and not with `known`.)
- `feed.state`: `live` · `slowed` (pacing to stay inside the daily limit) · `exhausted` (limit reached, data is
  old) · `down` (upstream failing).
- `feed.ageMs` is null until the source has answered once. `remainingToday` and `limitToday` are null for a
  source without a daily limit.
- `shape` is the map silhouette: `jet` · `heavy` · `regional` · `turboprop` · `light` · `helicopter` ·
  `glider` · `balloon` · `drone` · `vehicle` · `unknown`.
- `outline` is a closer one for some types: `smalljet` · `b787` · `b777` · `b747` · `a380` · `a340` · `trijet` · `md80` ·
  `crj` · `bizjet` · `dash8` · `quadprop` · `twin` · `airlifter` · `fighter`, or another `shape`. Null where `shape` is all
  there is. An app that doesn't know it draws `shape`.
- `altitude`, `speed`, `track`, `verticalRate`, `callsign`, `registration`, `typeCode` may be null.
- At most 1,500 aircraft; `truncated` says more were left out. They are then thinned out evenly over the box, and each
  place keeps its highest, so that a view of the whole world has no empty continents.
- `features.flightPlans` in `/info` says whether the SWIM service is configured. `refreshAfterMs` is
  when new data can exist, at most 10 minutes, and 0 with `known`. The client waits at least that long.

## `GET /api/v1/aircraft/{hex}`

One aircraft, for the sheet. 404 when it has not been seen for 10 minutes and is no estimate either.

Opening an estimate asks the source for this aircraft at once, and the answer is its report. If that takes longer than 3 s,
the answer is still the estimate, with a `refreshAfterMs` of 1000. If no source sees it, it stays an estimate, and the
source is asked again after 30 s at the earliest, however often an app comes back.

```json
{
  "now": 0,
  "refreshAfterMs": 8000,
  "feed": {},
  "aircraft": { "…": "as above" },
  "flight": {
    "number": "DL2824",
    "callsign": "DAL2824",
    "airline": {
      "icao": "DAL",
      "iata": "DL",
      "name": "Delta Air Lines",
      "logoUrl": "/api/v1/airlines/DAL/logo"
    },
    "origin": {
      "icao": "KMCO",
      "iata": "MCO",
      "name": "Orlando International Airport",
      "shortName": "Orlando Intl",
      "city": "Orlando",
      "country": "US",
      "lat": 28.4294,
      "lon": -81.309,
      "elevation": 96
    },
    "destination": { "…": "same shape" },
    "routeConfidence": "likely"
  },
  "airframe": {
    "typeCode": "B738",
    "manufacturer": "Boeing",
    "model": "737-800",
    "name": "Boeing 737-800",
    "kind": "Airliner",
    "registration": "N3764D",
    "country": "United States"
  },
  "trail": [[-84.5123, 39.1021, 3200, 1798828600000]],
  "usual": {
    "flights": 14,
    "before": [[-81.309, 28.4294], [-82.1, 31.02], [-84.5123, 39.1021]],
    "ahead": [[-84.6012, 39.2234], [-84.6678, 39.0488]]
  },
  "corridor": null,
  "progress": {
    "fraction": 0.97,
    "flownNm": 658,
    "remainingNm": 14,
    "etaMs": 1798829300000
  },
  "plan": null
}
```

- `flight` is null for an aircraft with no airline-style callsign. `origin` / `destination` are null when no
  route is known; both come together.
- `routeConfidence`: `likely` (the aircraft is where that leg would put it) · `unconfirmed` · `filed`
  (from the plan). The app marks an unconfirmed route as such.
- `trail`: `[lon, lat, altitude|null, at]`, oldest first. With the SWIM service it starts where that first saw the
  flight. Otherwise it is what this server has seen, also before a restart and before an ocean. With OpenSky switched on it
  is also what that saw since takeoff, unless `usual` says where the flight came from. While OpenSky is being asked,
  `refreshAfterMs` is 1500 at most. Two points that are more than 20 minutes and 60 nautical miles apart have a part between
  them that nobody saw.
- `usual`: how flights between these two airports get there, from those that this server has seen. Lines of at most 60
  `[lon, lat]`, with longitudes in -180 to 180, so a line can jump over the date line. They are not what this flight has
  done or has filed, and an app says so.
  - `flights`: how many took this way.
  - `before`: from the origin to the first point of `trail`. Empty when the trail begins at the airport, and when it begins
    where nobody usually flies.
  - `ahead`: from the aircraft to the destination. Empty for the last miles, and when the aircraft is on no usual way.
  - Null without a route, on the ground, when fewer than 2 flights were seen on a way, and when both lines would be empty.
- `corridor`: from the aircraft to the destination along the [air corridors](#get-apiv1corridorsbboxwestsoutheastnorth) that
  other flights take, whatever they come from and go to. It is there when `usual.ahead` isn't, and is a line like that one,
  with the same honesty: it isn't what this flight has filed. Null without a route, on the ground, when hardly anybody was
  seen on the way there, and for the last miles.
- `progress` is null without a route. Distances and the time are along the usual way where there is one, else along
  `corridor`, else along the great circle. None of it is a filed time.
- `plan` comes from the SWIM service. It is null without one, and when nobody has filed a plan under that callsign.
  When it is there, its origin and destination win over the free route and `routeConfidence` is `filed`. `status` is
  `Scheduled`, `En route`, `Landed`, `Canceled` or null. Any of the times may be null:

```json
{
  "source": "SWIM",
  "status": "En route",
  "departure": { "scheduled": 0, "estimated": 0, "actual": 0 },
  "arrival": { "scheduled": 0, "estimated": 0, "actual": null },
  "filedRoute": "…",
  "filedAltitude": 36000
}
```

## `GET /api/v1/aircraft/{hex}/livery`

What this very aircraft is painted like, drawn from the side. 404 when there is no drawing of it, or `features.liveries`
is off.

```json
{
  "name": "Team USA",
  "special": true,
  "imageUrl": "/api/v1/liveries/n521dn",
  "width": 1200,
  "height": 298,
  "credit": "everylivery.com",
  "sourceUrl": "https://everylivery.com/n521dn"
}
```

- `name` is null when the source has none. `special` is false for the airline's usual colors.
- `imageUrl` is a transparent image, the nose to the left, without space around it. It needs a signed-in request.
- The app writes "Aircraft image: everylivery.com" next to it, with a link to `sourceUrl`. That is the license.

## `GET /api/v1/aircraft/{hex}/photo`

```json
{
  "imageUrl": "/api/v1/photos/157126618",
  "width": 1280,
  "height": 720,
  "author": "4300streetcar",
  "license": "CC BY 4.0",
  "licenseUrl": "https://creativecommons.org/licenses/by/4.0",
  "sourceUrl": "https://commons.wikimedia.org/wiki/File:…"
}
```

404 when there is no freely licensed photo of that registration; `author` is null when its page names nobody.
`GET /api/v1/photos/{id}` returns the image (cached on disk); it only serves ids this server has already
resolved. Either may answer 503: try again later, it doesn't mean there is no photo.

## `GET /api/v1/corridors?bbox=west,south,east,north`

Where airliners usually fly, as GeoJSON that a map can take as it is. `bbox` may cross the antimeridian.

```json
{
  "type": "FeatureCollection",
  "truncated": false,
  "features": [
    {
      "type": "Feature",
      "properties": { "strength": 0.62 },
      "geometry": {
        "type": "MultiLineString",
        "coordinates": [[[6.012, 50.031], [8.44, 50.02], [11.002, 49.973]]]
      }
    }
  ]
}
```

- Every line runs in the direction of flight. Two ways along one airway are two lines.
- `strength` is how busy they are, from above 0 to 1 for the busiest in the world, on a logarithmic scale. There is one
  feature for each of at most 8 strengths, the busiest last, so that it is drawn over the others. At least 3 flights were
  seen on each line, and nothing says who they were.
- At most 12,000 places, the busiest lines first; `truncated` says that there are more. Zoomed in, there are more of them,
  and finer ones. No line crosses the antimeridian.
- They change over days, and an answer is good for 5 minutes.
- Empty while nothing has been learned. `features.corridors` in `/info` is false on a server that doesn't learn.

## `GET /api/v1/airlines/{icao}/logo`

PNG, cached. 404 when there is none; the app then draws the airline's initials.

## `GET /api/v1/search?q=`

Flight numbers (`DL2824`, `delta 2824`), callsigns, registrations, hex addresses, airports (code, name, city).
2–40 characters.

```json
{
  "aircraft": [
    {
      "aircraft": {},
      "title": "DL2824",
      "subtitle": "Delta Air Lines · 737-800"
    }
  ],
  "airports": [
    {
      "icao": "KCVG",
      "iata": "CVG",
      "name": "…",
      "shortName": "…",
      "city": "Cincinnati",
      "country": "US",
      "lat": 0,
      "lon": 0,
      "elevation": 896
    }
  ]
}
```

Looks at aircraft already known first and asks upstream only for an exact callsign, registration or hex that
isn't, because lookups and the map share what the source allows.

## `POST /api/v1/telemetry/traces` and `POST /api/v1/telemetry/logs`

Where the apps send their own telemetry, in OTLP/HTTP JSON, exactly as `/v1/traces` and `/v1/logs` of an
OpenTelemetry collector take it. The server passes the body on to the collector in
`OTEL_EXPORTER_OTLP_ENDPOINT`. See `TELEMETRY.md` for what is recorded.

The apps are never given the collector's address. An address built into an app is public, above all in the
web app, and a collector usually takes whatever is posted to it. Here only somebody who may use the server
can reach it.

- Guarded like the rest of `/api/v1`. The body is at most 1 MB, `Content-Type: application/json`.
- `202`: the collector took it. Forget it.
- `400`, `413`, `415`: it will never be taken. Forget it.
- `404`: the server has no collector, and `features.telemetry` in `/api/v1/info` is `false`. Send nothing.
- `429`, `503`: try again later. `503` covers every way the collector can fail, and never says which
  collector.

Every other API call may carry a W3C `traceparent`, so the app's span and the server's are one trace.

## Map files (public)

- `GET /map/style/{dark|light}.json` — MapLibre style, tile URL filled in from configuration.
- `GET /map/glyphs/{fontstack}/{range}.pbf`, `GET /map/sprites/{name}[@2x|@3x].{json,png}`
- `GET /map/airports.geojson` — points: `icao`, `iata`, `name` (the short one), `rank` (0 largest, to 2).
- `GET /map/runways.geojson` — lines: `airport`, `name`, `widthFt`.

The style's layer and sprite names are part of this contract: the app draws aircraft from the sprites
`plane-<shape>` (signed distance fields, one per `shape` and `outline`) and the selected callsign on `pill-dark` /
`pill-light`. Both are generated by `tools/map`.
