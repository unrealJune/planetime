using System.Collections.Concurrent;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Logos;
using Planetime.Server.Reference;
using Planetime.Server.Swim;
using Planetime.Server.Ways;

namespace Planetime.Server.Flights;

// The answer of GET /api/v1/aircraft/{hex}. See docs/API.md.
public sealed record AircraftDetail(
    long Now, long RefreshAfterMs, FeedStatus Feed, Aircraft Aircraft, Flight? Flight, Airframe Airframe,
    IReadOnlyList<TrailPoint> Trail, Usual? Usual, IReadOnlyList<double[]>? Corridor, Progress? Progress, FlightPlan? Plan);

public sealed record Flight(string Number, string Callsign, Airline Airline, Airport? Origin, Airport? Destination, string? RouteConfidence);

public sealed record Airline(string Icao, string? Iata, string Name, string? LogoUrl);

public sealed record Airframe(string? TypeCode, string? Manufacturer, string? Model, string? Name, string? Kind, string? Registration, string? Country);

/// <summary>How flights between the same airports get there. Lines of <c>[lon, lat]</c>.</summary>
public sealed record Usual(int Flights, IReadOnlyList<double[]> Before, IReadOnlyList<double[]> Ahead);

public sealed record Progress(double Fraction, int FlownNm, int RemainingNm, long? EtaMs);

/// <summary>Puts everything known about one aircraft together for its sheet.</summary>
public sealed class FlightDetails(
    AircraftStore store, LiveFeed feed, Routes routes, SwimClient swim, Airlines airlines, Airports airports, AircraftTypes types,
    Countries countries, AirlineLogos logos, OpenSky past, KnownWays known, Corridors corridors, TimeProvider clock)
{
    private static readonly TimeSpan Visible = TimeSpan.FromMinutes(10);
    // What is not here by then arrives with the next refresh; the sheet should not wait for it.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2.5);

    /// <summary>First seen this near to the airport, a flight has only just left, and nothing is missing.</summary>
    private const double LeftNm = 10;

    /// <summary>When to ask again while the way it has come is being looked up.</summary>
    private const long PastSoonMs = 1500;

    private readonly ConcurrentDictionary<(string Hex, string Callsign), SettledLeg> _settled = new();

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>An aircraft that was seen in the last ten minutes, or is on the map as an estimate.</summary>
    public Sighting? Find(string hex) => store.Find(hex.ToLowerInvariant()) is { } seen && (seen.Now is not null || Now - seen.ReportedAt <= Visible.TotalMilliseconds) ? seen : null;

    public async Task<AircraftDetail?> DescribeAsync(string hex, CancellationToken cancel)
    {
        if (Find(hex) is not { } shown) return null;
        var view = await feed.FollowAsync(shown, cancel);
        // An estimate can end here, when the aircraft isn't where it should be.
        if (Find(hex) is not { } seen) return null;
        var aircraft = seen.Now ?? seen.Aircraft;

        var named = FlightNumbers.Read(aircraft.Callsign, airlines);
        Flight? flight = null;
        FiledFlight? filed = null;
        Leg? leg = null;
        if (named is var (airline, number))
        {
            var route = SoonAsync(routes.FindAsync(airline.Icao + aircraft.Callsign![3..], cancel), cancel);
            filed = await SoonAsync(swim.FindAsync(aircraft.Callsign!, cancel), cancel);
            (leg, var confidence) = Settle(aircraft, await route, filed);
            flight = new Flight(number, aircraft.Callsign!, new Airline(airline.Icao, airline.Iata, airline.Name, logos.UrlFor(airline)), leg?.Origin, leg?.Destination, confidence);
        }

        var trail = Trail(seen, filed);
        var ahead = leg is null || aircraft.OnGround ? null : known.Onward(leg, aircraft.Lat, aircraft.Lon, aircraft.Track);
        var before = leg is null || aircraft.OnGround ? null : Before(leg, trail, aircraft);
        var usual = (ahead ?? before) is { } way ? new Usual(way.Flights, [.. before?.Draw().Reverse() ?? []], ahead?.Draw() ?? []) : null;
        // Too few have gone between these two airports, but others fly the same corridors.
        var along = leg is null || aircraft.OnGround || ahead is not null || aircraft.Track is not { } track ? null : corridors.To(aircraft.Lat, aircraft.Lon, track, leg.Destination);

        // Where flights usually come from is known here, and OpenSky has better things to do.
        var refreshAfter = filed is null && before is null && past.Ask(seen) ? Math.Min(view.RefreshAfterMs, PastSoonMs) : view.RefreshAfterMs;
        return new AircraftDetail(Now, refreshAfter, view.Feed, aircraft, flight, Describe(aircraft), trail, usual, along?.Draw(), Measure(aircraft, leg, ahead, along), filed?.Plan);
    }

    /// <summary>The way back from where it was first seen. Null when it was seen from the beginning, or comes from somewhere unusual.</summary>
    private Followed? Before(Leg leg, IReadOnlyList<TrailPoint> trail, Aircraft aircraft)
    {
        if (trail is not [var first, ..] || Sphere.Distance(first.Lat, first.Lon, leg.Origin.Lat, leg.Origin.Lon) < LeftNm) return null;
        var next = trail.FirstOrDefault(point => Sphere.Distance(first.Lat, first.Lon, point.Lat, point.Lon) > 2);
        return known.Back(leg, first.Lat, first.Lon, next.At > 0 ? Sphere.Bearing(first.Lat, first.Lon, next.Lat, next.Lon) : aircraft.Track);
    }

    public Airframe Describe(Aircraft aircraft)
    {
        var type = types.Find(aircraft.TypeCode);
        return new Airframe(aircraft.TypeCode, type?.Manufacturer, type?.Model, type?.Name, type?.Kind, aircraft.Registration, countries.Of(aircraft.Hex));
    }

    /// <summary>A filed plan wins. Otherwise the leg that fits, which then stays: a go-around must not turn an arrival into a departure.</summary>
    private (Leg? Leg, string? Confidence) Settle(Aircraft aircraft, IReadOnlyList<Airport>? route, FiledFlight? filed)
    {
        if (airports.Find(filed?.Origin) is { } from && airports.Find(filed?.Destination) is { } to) return (new Leg(from, to), "filed");
        var seen = known.LegsOf(aircraft.Callsign);
        if (route is null && seen.Count == 0) return (null, null);

        foreach (var (flight, settled) in _settled)
        {
            if (Now - settled.At > TimeSpan.FromMinutes(30).TotalMilliseconds) _settled.TryRemove(flight, out _);
        }

        var key = (aircraft.Hex, aircraft.Callsign!);
        if (_settled.TryGetValue(key, out var old))
        {
            // Having landed, the same callsign may set out again on the next leg.
            var landed = aircraft.OnGround && Sphere.Distance(aircraft.Lat, aircraft.Lon, old.Leg.Destination.Lat, old.Leg.Destination.Lon) < 5;
            if (!(old.Landed && !aircraft.OnGround) && Legs.Misfit(old.Leg, aircraft) < Legs.Absurd)
            {
                _settled[key] = old with { At = Now, Landed = old.Landed || landed };
                return (old.Leg, "likely");
            }
            _settled.TryRemove(key, out _);
        }

        // What the files say comes first. They can be old, and then what was seen here fits better.
        bool IsUsual(Leg leg) => known.Onward(leg, aircraft.Lat, aircraft.Lon, aircraft.Track) is not null;
        var found = route is null ? null : Legs.Choose(Legs.Of(route), aircraft, IsUsual);
        if (found is not { Likely: true }) found = Legs.Choose(seen, aircraft, IsUsual) ?? found;
        if (found is not var (leg, likely)) return (null, null);
        if (likely) _settled[key] = new SettledLeg(leg, Now, false);
        return (leg, likely ? "likely" : "unconfirmed");
    }

    /// <summary>
    /// Where the service saw it since takeoff, and what is known here from before and after. The service starts over when it is
    /// restarted, so it can have missed the beginning.
    /// </summary>
    private static IReadOnlyList<TrailPoint> Trail(Sighting seen, FiledFlight? filed)
    {
        if (filed is null or { Track.Count: 0 }) return seen.Trail;
        var (first, last, tookOff) = (filed.Track[0], filed.Track[^1], filed.Plan.Departure.Actual ?? 0);
        return [.. seen.Trail.Where(point => point.At >= tookOff && point.At < first.At), .. filed.Track, .. seen.Trail.Where(point => point.At > last.At)];
    }

    private Progress? Measure(Aircraft aircraft, Leg? leg, Followed? way, Followed? along)
    {
        if (leg is not var (origin, destination)) return null;
        var remaining = way?.RemainingNm ?? along?.RemainingNm ?? Sphere.Distance(aircraft.Lat, aircraft.Lon, destination.Lat, destination.Lon);
        var flown = way is not null ? way.LengthNm - remaining : Sphere.Distance(origin.Lat, origin.Lon, aircraft.Lat, aircraft.Lon);
        long? eta = aircraft is { OnGround: false, Speed: > 60 and var speed } ? Now + (long)(Hours(remaining, Pace(aircraft, remaining, speed)) * 3_600_000) : null;
        return new Progress(Math.Round(flown / Math.Max(1, flown + remaining), 3), (int)Math.Round(flown), (int)Math.Round(remaining), eta);
    }

    /// <summary>How fast the rest will go. Still low and far from landing, it has yet to speed up: its climb says nothing about the way.</summary>
    internal static int Pace(Aircraft aircraft, double remaining, int speed)
    {
        var (cruise, level) = aircraft.Shape switch
        {
            "heavy" => (480, 25_000),
            "jet" => (450, 25_000),
            "regional" => (430, 25_000),
            "turboprop" => (270, 14_000),
            _ => (0, 0),
        };
        return remaining > 150 && aircraft.Altitude < level ? Math.Max(speed, cruise) : speed;
    }

    /// <summary>At today's speed, except for the last 40 nm, which nobody flies at cruising speed.</summary>
    private static double Hours(double remaining, int speed)
    {
        const double approach = 40, approachSpeed = 210;
        if (speed <= approachSpeed) return remaining / speed;
        return Math.Max(0, remaining - approach) / speed + Math.Min(remaining, approach) / approachSpeed;
    }

    private static async Task<T?> SoonAsync<T>(Task<T?> task, CancellationToken cancel) where T : class
    {
        try { return await task.WaitAsync(Patience, cancel); }
        catch (TimeoutException) { return null; }
    }

    private sealed record SettledLeg(Leg Leg, long At, bool Landed);
}
