<p align="center"><img src="app/assets/icon.png" width="128" alt=""></p>

# Planetime

Every aircraft overhead, live, on a map of your own. Tap one to see where it is going, how far along it is
and what it looks like.

- **Native on both phones.** SwiftUI and Liquid Glass on iOS, Jetpack Compose and Material 3 Expressive on
  Android, from one Expo project. There is a web app as well.
- **Free data.** Live positions come from [adsb.fi](https://adsb.fi/), routes and airports from open data,
  photos from Wikimedia Commons. In the United States it can take the FAA's own feeds instead, with filed routes and
  times.
- **Your server.** One small ASP.NET Core container does the asking, so a whole household counts as one and no
  key is ever inside an app.
- **Your sign-in.** Any OpenID Connect provider, such as authentik. The apps and the web use the same public
  client with PKCE.
- **Your map.** Any vector tiles in the OpenMapTiles schema. OpenFreeMap when you have none.

## Run it

```sh
cp .env.example .env     # says what each setting does
docker compose -f deploy/docker-compose.yml up --build
```

The web app is then on <http://localhost:8000>. For the phone apps, enter your server's address when they first
open. The Android app is on every [release](../../releases/latest) as `planetime.apk`, for 64-bit ARM phones. It is
signed with the key that every Expo project starts with, so get it from nowhere else, or build your own.

On Kubernetes, use the chart in [`deploy/helm/planetime`](deploy/helm/planetime/values.yaml). Each release
publishes it, with the image, to the registry of whoever owns the repository:

```sh
helm install planetime oci://ghcr.io/<owner>/charts/planetime \
  --set image.repository=ghcr.io/<owner>/planetime \
  --set publicUrl=https://planetime.example.com \
  --set auth.mode=oidc \
  --set auth.authority=https://auth.example.com/application/o/planetime/ \
  --set auth.clientId=planetime
```

[server/README.md](server/README.md) has every setting and how to set up authentik.

## Build the apps

```sh
cd app
mise install             # bun, node and java, as pinned in mise.toml
bun install
cp .env.example .env     # your own app id, and your server's address if you like
bun run ios              # or: bun run android, bun run web
```

Without a server of your own at hand, run one with a simulated sky. It spends nobody's allowance:

```sh
cd server
mise install
PLANETIME_REPLAY=1 dotnet run --project src/Planetime.Server
```

A phone on the same network reaches it at `http://<your computer>:5240`. Android 17 asks once whether the app may
connect to devices nearby; that is this.

## Read more

| | |
| --- | --- |
| [DESIGN.md](DESIGN.md) | What it should look and feel like on each platform |
| [docs/API.md](docs/API.md) | The contract between the server and the apps |
| [docs/DATA-SOURCES.md](docs/DATA-SOURCES.md) | Where everything comes from, its terms and its limits |
| [docs/TELEMETRY.md](docs/TELEMETRY.md) | What is measured, what never is, and where it goes |
| [swim/README.md](swim/README.md) | The FAA's feeds: what they need and how fast they are read |
| [AGENTS.md](AGENTS.md) | How to work on it |

For looking at the sky, not for navigation: positions are late, incomplete and sometimes wrong.

## License

[AGPL-3.0](LICENSE). If you run a modified Planetime as a network service, offer its users the source. The data and
the fonts have their own terms: see [docs/DATA-SOURCES.md](docs/DATA-SOURCES.md) and
[server/README.md](server/README.md#generated-files).
