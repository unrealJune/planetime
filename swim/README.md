# SWIM for Planetime

Keeps every flight over the United States in memory, from the FAA's own feeds, and answers Planetime's server
about them. With it nobody else has to be asked for positions or routes, and there is no daily limit.

```
FAA SWIM (Solace) --XML--> this, in Rust --JSON--> Planetime's server --> the apps
```

- **What it knows.** Position, altitude, speed, type and registration; the filed route, origin and destination;
  scheduled, estimated and actual times; where a flight has been. No gates: no feed has them.
- **Where.** The United States and the oceans its controllers look after. Elsewhere the sky is empty.
- **How fresh.** En route every flight is reported about every 12 seconds, near airports more often. That is the
  feed's pace. Being quick here doesn't make it fresher, it makes it cheap to run.

## Try it without an account

```sh
cd swim
SWIM_FAKE=7000 cargo run --release
curl "localhost:8090/v2/point/39/-95/250"
```

Then `Swim__Url=http://localhost:8090` in the server's environment puts that made-up sky on the map.

## Set it up

1. **An account.** Sign up at the [SWIFT Portal](https://portal.swim.faa.gov), read and accept the FAA's
   agreement, and subscribe to SFDPS (en route and plans), STDDS (around airports) and TFMS (times). Each
   subscription gets a queue, a user and a password. The FAA switches off a subscription that nobody reads for
   60 days.
2. **Solace's library.** The feeds come through a message broker made by Solace, and talking to it takes their C library.
   That costs nothing, but each user has to accept
   [their license](https://www.nuget.org/packages/SolaceSystems.Solclient.Messaging/10.30.1/license), so the library is
   not in the image. Once you have, the chart fetches it when the pod starts:

   ```yaml
   swim:
     enabled: true
     existingSecret: planetime-swim
     library:
       url: https://api.nuget.org/v3-flatcontainer/solacesystems.solclient.messaging/10.30.1/solacesystems.solclient.messaging.10.30.1.nupkg
       sha512: b8543ffed7e9ee831bcd9965ee5359b5247ef8aed76f55a86de4aee07416dd00fc786d249e94c9b9be411f5acd5feafd00f676aeae99dc7ea0c51ee37e003b8d
   ```

   Anywhere else, take `runtimes/linux-x64/native/libsolclient.so` (or `linux-arm64`) out of that package, which is a
   ZIP file, and name it in `SWIM_SOLCLIENT`. It tells the broker this computer's login and host name, and nothing can
   change that, so run it in a container if they say who you are.
3. **The list of blocked aircraft.** Owners can ask the FAA not to be shown, and its terms bind you to that. Without the
   list, only flights under an airline's callsign are shown. With it in `SWIM_BLOCKED_FILE`, everybody else is, too. A
   new one comes every month and has to be in use within five business days; replacing the file is enough.

## Settings

| Variable | Default | |
| --- | --- | --- |
| `SWIM_USER`, `SWIM_PASSWORD` | | For all subscriptions |
| `SWIM_SFDPS_QUEUE`, `SWIM_STDDS_QUEUE`, `SWIM_TFMS_QUEUE` | | Each one set is listened to |
| `SWIM_<feed>_USER`, `_PASSWORD`, `_URL`, `_VPN` | the FAA's | Where one subscription differs |
| `SWIM_<feed>_FLOWS` | `2` | How many messages may be on their way at once, in portions; 1 to 32 |
| `SWIM_BLOCKED_FILE` | | One name to a line, or the first of several separated by commas |
| `SWIM_DATA` | | A folder for what goes on after a restart: see below. Without it nothing is written |
| `SWIM_SOLCLIENT` | `libsolclient.so.1` | Solace's library |
| `SWIM_CERTIFICATES` | `/etc/ssl/certs` | Whom to trust |
| `SWIM_LISTEN` | `127.0.0.1:8090` | In the image `0.0.0.0:8090`. There is no sign-in: keep it inside |
| `SWIM_FAKE` | | That many made-up flights |

Behind a network policy, this has to reach port 55443 of the FAA's broker and port 443 of nuget.org, and Planetime's
server has to reach port 8090 of this.

Run only one. A queue gives each message to a single reader, so two would each know half of the sky.

## Over a restart

Nearly everything comes again by itself within a minute. What doesn't is where a flight has been, and its filed route,
which is sent before it leaves. So with `SWIM_DATA` those are in a file, and every flight goes on where it was. The chart
does that on a small volume of its own (`swim.persistence`), and Docker Compose on a volume, too.

- **What is in it.** The flights in the air and those that have just landed, if they have a callsign and may be shown:
  position, type, registration, track, and the plan of that very flight. That is under a kilobyte for each, and so less
  than 1 MB for the 930 of a quiet evening.
- **What is not.** Messages, other plans, flights that are over, and whoever may not be shown. Nothing adds up over time:
  there is one file, `sky`, and each one replaces the one before.
- **When.** It is written when this is told to stop, every five minutes in case it isn't, and when the list of blocked
  aircraft changes. It is read once, at the start, if it is less than ten minutes old: that is when a silent aircraft is
  forgotten, too. A file that is older, damaged or from another version is ignored, and the log says why.
- **Who is blocked by then** doesn't come back. What is read goes the same way as news from the feeds, past the same list.

## What it answers

| Path | |
| --- | --- |
| `/v2/point/{lat}/{lon}/{nautical miles}` | In readsb's JSON; up to 1,000 |
| `/v2/callsign/{x}`, `/v2/registration/{x}`, `/v2/hex/{x}` | The same |
| `/v1/flight/{callsign}` | Plan and path: `tests/answers/flight.json` |
| `/v1/status` | Only counts. Planetime's server passes them on to telemetry |
| `/healthz`, `/readyz` | Whether it runs, and whether anything came in during the last two minutes |

While nothing comes in, everything but the status answers 503: an old sky looks just like a quiet one.

## Speed

`cargo bench`, on one core of an Apple M5 Pro. CI prints the same for x86.

| | Time | |
| --- | --- | --- |
| Read one message with 50 flights (SFDPS) | 26.3 µs | 4.0 GiB/s; quick-xml needs 107 µs only to walk through it |
| Read it and update the sky | 27.0 µs | 1.9 million positions a second |
| Find the 1,163 of 7,000 aircraft within 250 nm | 5.0 µs | |
| Find them and write the whole answer | 46 µs | |
| A flight's plan and path | 0.15 µs | |
| Keep 1,000 flights in the air with 133 points each | 5 ms | 902 kB. The feeds wait for 0.1 ms of it; most is the disk |
| Bring them back | 1.5 ms | |
| The same with 6,000 | 14 ms, 10 ms | 5.5 MB. The feeds wait for 1.3 ms |

### With the real feeds

On a small server, a few minutes after the start on the evening of 2027-01-01, with every service of the three products
subscribed to:

| | |
| --- | --- |
| Messages | 320 a second in three feeds, and 60 that are of no use here |
| Traffic | 0.9 MB a second compressed, which is **some 80 GB a day**; 2.9 MB a second to read |
| Memory | 23 MB, half of it Solace's library |
| Processor | 3% of one core, most of it for what the benchmark leaves out: encryption and compression |
| Could not be read | none of 83,000 messages |
| Aircraft | 3,900, and plans for 7,300 flights |

Around New York it had nearly every airline flight in the air that volunteers' receivers had, typically 2.3 km and 250 ft
apart, from fixes that were 14 s old.

To get by with less traffic, subscribe to nothing but flight data in SFDPS and TFMS, and TAIS and SMES in STDDS. SMES is
what moves on the ground at large airports, and the first to go if that is still too much.

How: the reader first finds every `<`, `>` and quote with SIMD (NEON, or AVX2 where there is one), and then visits only
those. Nothing is allocated or copied while reading. Positions are kept as unit vectors, so that a search is three
multiplications for each aircraft and no trigonometry.

## Work on it

```sh
cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test
```

- `tests/answers` is what this and Planetime's server have agreed on, and the tests of both read it. After a change,
  write it anew with `WRITE_ANSWERS=1 cargo test answers`, and run the server's tests.
- `tests/stand_in.c` stands in for Solace's library. The messages in `src/fake.rs` are made up from the formats' public
  descriptions. Nothing here is a recording of the real feeds.
- Names, positions and passwords never go into a log line.
