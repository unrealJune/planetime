# Where the data comes from

| Data                    | Source                                                                                             | Terms                                           | On by default   |
| ----------------------- | -------------------------------------------------------------------------------------------------- | ----------------------------------------------- | --------------- |
| Live positions          | [adsb.fi](https://github.com/adsbfi/opendata)                                                      | personal, non-commercial use, attribution       | yes             |
| Callsign → route        | [VRS standing data](https://github.com/vradarserver/standing-data)                                 | CC0                                             | yes             |
| Airlines                | VRS standing data                                                                                  | CC0                                             | yes             |
| Airports, runways       | [OurAirports](https://ourairports.com/data/)                                                       | public domain                                   | yes             |
| Aircraft photos         | [Wikimedia Commons](https://commons.wikimedia.org/)                                                | each photo's own license, shown with its author | yes             |
| Drawings of liveries    | [Every livery](https://everylivery.com/use)                                                        | free with a mention and a link                  | yes             |
| The way since takeoff   | [The OpenSky Network](https://opensky-network.org/)                                                | research and non-commercial use, see below      | no              |
| Airline logos           | a URL template you choose                                                                          | trademarks of their owners                      | configurable    |
| Base map                | any OpenMapTiles-schema tile server                                                                | OpenStreetMap, ODbL                             | yes             |
| Positions, plans, times | the FAA's [SWIM](https://www.faa.gov/air_traffic/technology/swim), with [swim/](../swim/README.md) | see below                                       | with an account |

## adsb.fi

Needs no key and sets no daily limit. [Its terms](https://github.com/adsbfi/opendata#terms) ask for three things:

- **One request a second** from each address. The server's map and its searches wait in one line for that.
- **Personal, non-commercial use only,** and no passing the data on. Use another source for anything else.
- **A mention with a link,** which every app shows from `/api/v1/info`.

What somebody looks at is asked for every 5 s, and everyone looking at the same sky shares one request. Phones glide each
aircraft along its track between updates.

The turns that nobody needs keep the rest of the world in memory, so that a map moved to Japan isn't empty. That goes on all
the time, at one request every 1.5 s. Places people have looked at lately are asked about every 2 minutes at most and all
others every 5, oceans never, and any trouble stops it for 5 minutes. There are about 700 places with airports, so a round
takes longer than that: the busiest come up every 6 to 7 minutes, and quiet ones a few times in two hours. In between, and
for half an hour at most, the server works out where each aircraft should be.

Everything behind one address shares the one request a second. While a server runs, another program there that asks adsb.fi
as well gets both of them refused.

## Routes

The files of Virtual Radar Server's standing data, straight from GitHub: one for each airline, and kept for a day. So
GitHub learns which airline somebody looks at, and not which flight.

Estimates follow these routes, too. For that the files of the airlines in view are fetched one after the other, and nobody
waits for them.

## Usual ways

With `Routes:Learn`, which is on by default, the server writes down how airline flights get from one airport to another: from
its own sky, when a flight is over. There are far fewer pairs of airports than flights, so after some days it knows how most
flights go on and where they came from, without asking anybody.

- **What is kept:** two airports, up to six lines between them, how many flights took each and on which day the last one did.
  For callsigns that the free routes don't know, also between which airports they fly. It is in `DATA_DIR/ways.gz`.
- **What is not:** aircraft, registrations, times, and anybody who isn't an airline. Military flights aren't either.
- **Only from what was reported.** That is what this server saw, and with OpenSky switched on also the beginning of the
  flights that somebody opened. Estimates are left out.
- **Only what may be shown.** Over the United States it learns from SWIM, which leaves out what has to stay hidden.
- **When it counts:** from the second flight on the same way, seen for most of it. A line is forgotten when nobody has flown
  it for 200 days, a callsign after 60.

### Air corridors

From the same flights the server learns where airliners fly at all, whatever they come from and go to. A flight between two
airports that too few were seen between follows these, and the apps can show them on the map.

- **What is kept:** places above 8,000 feet, and for each the direction of flight, about how many passed and on which day the
  last one did. It is in `DATA_DIR/corridors.gz`.
- **What is not:** who passed, from where, to where or when. The same flights are left out as above.
- **When it counts:** from the second flight for guesses, and from the third on the map. A flight counts half after 30
  days, and a place that only one has passed is forgotten after 5.

For the callsigns of flights that are over, the routes of every airline are fetched from GitHub once a day, one file a second
at most. GitHub then learns nothing about who looks at what.

## Every livery

Drawings of single aircraft in the colors they really wear. [Its page on use](https://everylivery.com/use) allows them
free of charge with the words "Aircraft image: everylivery.com" and a link, which the apps show next to each. The liveries
themselves, and the names and logos in them, belong to the airlines.

There is no API, so the server reads the page of an aircraft when somebody opens it: one request at a time, drawings kept
for 30 days, and aircraft without one for a day. If the pages change, drawings are missing and a warning is in the log.

## The OpenSky Network

Off by default, and needed less with every day that the server [learns usual ways](#usual-ways). With `OpenSky:Enabled=true`
the server asks [its API](https://openskynetwork.github.io/opensky-api/rest.html)
where a flight has been since takeoff, when somebody opens an aircraft that was first seen in the air and no usual way says
where it came from. That is one question for each flight, and none about a flight that SWIM knows or that is in SWIM's area. What OpenSky says about that area is
thrown away: it would show what SWIM leaves out on purpose.

When such a flight is over, its whole way counts for the usual ways and the air corridors, and those stay on this server. A
point of theirs every 15 minutes means that the flight went straight in between, so the server fills these parts in.

It needs no account. Each address has 400 credits a day for these questions, and one costs 4, so about 100 flights. After
that, and when anything goes wrong, lines start where the flight was first seen. OpenSky calls this part of its API
experimental.

Its API is for research and non-commercial use, and [its terms](https://opensky-network.org/about/terms-of-use) say what
else needs a license. Read them before you switch it on. The apps name OpenSky among their sources then.

## The FAA's SWIM

On when `Swim:Url` names the service in [swim/](../swim/README.md). It then takes the place of adsb.fi and of the free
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
