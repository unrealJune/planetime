# Working on Planetime

Read [DESIGN.md](DESIGN.md) before changing a screen and [docs/API.md](docs/API.md) before changing what the
server says. The order is: the contract, the server and its tests, then `app/src/core/api.ts` and the apps.

## Layout

```
app/                    Expo: iPhone, iPad, Android and the web
  src/core/             Plain TypeScript: units, geometry, gliding between updates, wire types. Tested
  src/data/             Server, sign-in, settings, telemetry
  src/map/              MapLibre: layers, camera, traffic
  src/{sky,flight,search,options,welcome}/   One folder per screen, one file per platform
  modules/              Native views that Expo UI lacks, and planetime-planes: the layer that draws the aircraft
server/                 ASP.NET Core on .NET 11: the API, the map's files, the web app
swim/                   Rust: the FAA's feeds, read and kept in memory for the server
tools/map/              Makes the map styles, the aircraft sprites and the icon
deploy/                 Docker Compose and the Helm chart. deploy/local is yours and ignored
```

## Rules

- **The repository is public.** Only `example.com` addresses go into it. Real ones are environment variables or
  live in ignored files. `tools/check-private.sh` looks for the terms in your `.private-terms`, and it is the
  pre-commit hook: `git config core.hooksPath tools/git-hooks`.
- **Nothing in an app is secret**, and that includes `EXPO_PUBLIC_*` and everything the web app serves. Keys,
  budgets and the telemetry collector's address stay on the server.
- **adsb.fi allows one request a second, and only personal, non-commercial use.** Work against the simulated sky
  (`PLANETIME_REPLAY=1`). Two things may ask: somebody looking, and `Feeds/World.cs`, which keeps the world in memory. That
  one takes only turns nobody waits for, asks about no place more often than every 2 to 5 minutes, and stops at any
  trouble. Never add a third, and never let an estimate stand in for asking where somebody looks.
- **OpenSky is asked once for a flight, when somebody opens it,** and never about one that SWIM knows, that is in SWIM's
  area, or that came along a usual way. What it says is learned from like what was reported here.
- **Usual ways and air corridors (`Ways/`) are about airports and places, not aircraft.** Only airline flights, only what
  was reported and may be shown, never an estimate, and no address, registration or time in the files. The tests for this
  are a gate.
- **Blocked aircraft stay hidden**, under every name they go by, also in what `SWIM_DATA` brings back after a restart. The
  tests for this in `swim/` are a gate, too.
- **Telemetry never holds a position, a map tile, a call sign, an aircraft's address, search text or a
  person.** The tests for this are a gate.
- **Native controls, not copies of them.** A screen is `Name.ios.tsx` in SwiftUI, `Name.android.tsx` in Compose
  and `Name.web.tsx`, and they share their props and nothing that is drawn.
- Say `license`, `color`, `gray`. Sentence case, no emoji, no exclamation marks.

## Checks

```sh
cd app && bun run format:check && bun run lint && bun run typecheck && bun run test && bun run web:export
cd server && dotnet test --solution Planetime.slnx
cd swim && cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test
helm lint deploy/helm/planetime --set image.repository=x,auth.mode=none
sh tools/check-private.sh
```

Then look at it on both phones, in light and dark, with the map in both styles, at the largest text size, and with
a flight that has no route.

## Things that have bitten

- A sheet has to say that it is gone **every** time it is closed, also when it never came up: `useSheets` waits
  for it before it shows the next one.
- `app/ios` and `app/android` are generated. Change `app.config.ts` or a module, then `bun run prebuild`.
- **The map has to keep up with the finger, with 1,500 aircraft in view.** No layer gets a `symbol-sort-key`: MapLibre
  draws every distinct key on its own, and what comes first in the data wins a collision anyway. On the phones the
  aircraft are not symbols at all but one draw call of `modules/planetime-planes`, whose `planes.hpp` moves them exactly as
  `core/glide.ts` does. Change both or neither. The web still uses symbols.
- CocoaPods needs a UTF-8 locale: `export LANG=en_US.UTF-8`.
- `metro.config.js` proxies `/api` and `/map` for the web in development, because the web app has no setting for
  another server: it belongs to the one that serves it.
