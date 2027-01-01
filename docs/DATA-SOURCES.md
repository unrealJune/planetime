# Where the data comes from

| Data                    | Source                                                                                             | Terms                                           | On by default   |
| ----------------------- | -------------------------------------------------------------------------------------------------- | ----------------------------------------------- | --------------- |
| Live positions          | [adsb.lol](https://www.adsb.lol/docs/open-data/api)                                                | ODbL 1.0, attribution                           | yes             |
| Callsign → route        | [VRS standing data](https://github.com/vradarserver/standing-data), via adsb.lol's mirror          | CC0                                             | yes             |
| Airlines                | VRS standing data                                                                                  | CC0                                             | yes             |
| Airports, runways       | [OurAirports](https://ourairports.com/data/)                                                       | public domain                                   | yes             |
| Aircraft photos         | [Wikimedia Commons](https://commons.wikimedia.org/)                                                | each photo's own license, shown with its author | yes             |
| Airline logos           | a URL template you choose                                                                          | trademarks of their owners                      | configurable    |
| Base map                | any OpenMapTiles-schema tile server                                                                | OpenStreetMap, ODbL                             | yes             |
| Positions, plans, times | the FAA's [SWIM](https://www.faa.gov/air_traffic/technology/swim), with [swim/](../swim/README.md) | see below                                       | with an account |

## adsb.lol's daily limit

| Key                                                         | Requests per day |
| ----------------------------------------------------------- | ---------------- |
| none                                                        | 500 per IP       |
| ad-hoc key (free, [request form](https://www.adsb.lol/mmb)) | 1,000            |
| feeder key (free, for running a receiver that feeds them)   | 7,200            |

A day is 86,400 s; polling every 5 s around the clock would take 17,280. So the server polls only while
someone is looking, shares one request between everyone looking at the same sky, and slows down as the day's
allowance runs low. Phones glide each aircraft along its track between updates.

## The FAA's SWIM

On when `Swim:Url` names the service in [swim/](../swim/README.md). It then takes the place of adsb.lol and of the free
routes, and adds filed routes and times. It covers the United States with Alaska, Hawaii, Puerto Rico and the sea around
them, and nothing else. Europe's counterpart,
[EUROCONTROL's B2B services](https://www.eurocontrol.int/service/network-manager-business-business-b2b-web-services), is
for airlines, airports and the like.

`Swim:Only=false` keeps the other sources for the rest of the world, and for when the service fails. Each place belongs to
one of them, and the line is in `server/src/Planetime.Server/Swim/SwimCoverage.cs`. They are never added up over the United
States: that would show what SWIM leaves out on purpose.

The FAA gives access free of charge to whoever signs its agreement. What matters most in it:

- **Blocked aircraft stay hidden.** Owners can have theirs taken out of public displays, and whoever shows the data has to
  apply the FAA's monthly list within five business days. Without the list, this shows only airline flights.
- **It is not the FAA's word.** What is passed on must not be called FAA data, so the app calls the source SWIM and says
  that this server has processed it.
- **You answer for your use,** including the FAA's legal costs if it comes to that. Read the agreement before you sign.
