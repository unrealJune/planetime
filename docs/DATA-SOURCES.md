# Where the data comes from

| Data                      | Source                                                                                    | Terms                                           | On by default |
| ------------------------- | ----------------------------------------------------------------------------------------- | ----------------------------------------------- | ------------- |
| Live positions            | [adsb.lol](https://www.adsb.lol/docs/open-data/api)                                       | ODbL 1.0, attribution                           | yes           |
| Callsign → route          | [VRS standing data](https://github.com/vradarserver/standing-data), via adsb.lol's mirror | CC0                                             | yes           |
| Airlines                  | VRS standing data                                                                         | CC0                                             | yes           |
| Airports, runways         | [OurAirports](https://ourairports.com/data/)                                              | public domain                                   | yes           |
| Aircraft photos           | [Wikimedia Commons](https://commons.wikimedia.org/)                                       | each photo's own license, shown with its author | yes           |
| Airline logos             | a URL template you choose                                                                 | trademarks of their owners                      | configurable  |
| Base map                  | any OpenMapTiles-schema tile server                                                       | OpenStreetMap, ODbL                             | yes           |
| Gates, times, filed route | [FlightAware AeroAPI](https://www.flightaware.com/commercial/aeroapi/)                    | see below                                       | with a key    |

## adsb.lol's daily limit

| Key                                                         | Requests per day |
| ----------------------------------------------------------- | ---------------- |
| none                                                        | 500 per IP       |
| ad-hoc key (free, [request form](https://www.adsb.lol/mmb)) | 1,000            |
| feeder key (free, for running a receiver that feeds them)   | 7,200            |

A day is 86,400 s; polling every 5 s around the clock would take 17,280. So the server polls only while
someone is looking, shares one request between everyone looking at the same sky, and slows down as the day's
allowance runs low. Phones glide each aircraft along its track between updates.

## AeroAPI

On when `AeroApi:ApiKey` is set. It adds what ADS-B can't know: gates, terminals, scheduled and actual times,
codeshares, and the path since takeoff.

- Asked only when someone opens a flight: one `/flights/{ident}` ($0.005) and one `/track` ($0.012), so about
  290 flights on the $5 of free use a month. Answers are cached and shared.
- Spending stops at `AeroApi:MonthlyBudgetUsd` (default 5). The running total is kept in the data volume.
- The Personal tier allows 10 result sets a minute; the server keeps under it.
- Nothing raw is kept past 30 days, which the license requires.
- **License note.** The Personal license (July 2026), "Licensee shall not" item 12, rules out using AeroAPI data
  "in conjunction with or as a backfill to" another real-time flight data provider without FlightAware's written
  permission, and adsb.lol is one. So AeroAPI is off unless you set a key, and everything else works the same
  without it. Before you set one, read the license that came with it, and ask FlightAware if it does not cover
  what you do.
