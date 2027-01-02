using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Ways;

/// <summary>Reads what a flight that is over has to tell: from where to where it was, and which way it took.</summary>
public static class Flown
{
    /// <summary>A flight need not have been seen on the first and the last miles, where there are often no receivers.</summary>
    private const double MissedNm = 40, MissedPart = 0.2;
    private const double ShortestNm = 40;
    /// <summary>Longer than the shortest way by this much, it has waited, gone round or turned back.</summary>
    private const double DetourPart = 1.4, DetourNm = 80;
    /// <summary>From New York to Europe nobody listens for two thirds of the way.</summary>
    private const float MostUnseen = 0.75f;
    private static readonly long Silence = (long)TimeSpan.FromMinutes(20).TotalMilliseconds;
    private const double SilenceNm = 60;

    /// <summary>To say at which airport it was from nothing but a position, it has to be this near and this low.</summary>
    private const double AtAirportNm = 12;
    private const int LowFt = 6_000;

    /// <summary>The last time it was in the air, from one time on the ground to the next as far as those were seen.</summary>
    public static IReadOnlyList<TrailPoint> LastFlight(IReadOnlyList<TrailPoint> trail)
    {
        static bool IsGround(TrailPoint point) => point.Altitude is null or <= 0;
        var last = trail.Count - 1;
        while (last >= 0 && IsGround(trail[last])) last--;
        if (last < 0) return [];
        var first = last;
        while (first > 0 && !IsGround(trail[first - 1])) first--;
        return [.. trail.Skip(Math.Max(0, first - 1)).Take(Math.Min(trail.Count - 1, last + 1) - Math.Max(0, first - 1) + 1)];
    }

    /// <summary>Which of some legs a flight has just done. Null when it was none of them.</summary>
    public static Leg? Which(IEnumerable<Leg> legs, IReadOnlyList<TrailPoint> flight)
    {
        if (flight.Count < 2) return null;
        return legs.Select(leg => (leg, missed: Missed(leg, flight))).Where(each => each.missed is var (start, end) && Math.Max(start, end) <= MayMiss(each.leg))
            .OrderBy(each => each.missed.Start + each.missed.End).FirstOrDefault().leg;
    }

    /// <summary>The leg between the airports where it was seen on the ground or just above it. Null when that could be others, too.</summary>
    public static Leg? Seen(Airports airports, IReadOnlyList<TrailPoint> flight)
    {
        if (flight.Count < 2 || At(airports, flight[0]) is not { } from || At(airports, flight[^1]) is not { } to) return null;
        var leg = new Leg(from, to);
        return leg.LengthNm >= ShortestNm ? leg : null;
    }

    private static Airport? At(Airports airports, TrailPoint point)
    {
        var near = airports.All
            .Where(airport => airport.Iata is not null && Math.Abs(airport.Lat - point.Lat) * 60 <= AtAirportNm)
            .Select(airport => (airport, distance: Sphere.Distance(point.Lat, point.Lon, airport.Lat, airport.Lon)))
            .Where(each => each.distance <= AtAirportNm)
            .OrderBy(each => each.distance).Take(2).ToList();
        if (near is not [var (nearest, distance), ..] || (point.Altitude ?? 0) - (nearest.Elevation ?? 0) > LowFt) return null;
        return near is [_, var (_, next)] && next < distance * 2 + 1 ? null : nearest;
    }

    private static double MayMiss(Leg leg) => Math.Max(MissedNm, leg.LengthNm * MissedPart);

    private static (double Start, double End) Missed(Leg leg, IReadOnlyList<TrailPoint> flight) => (
        Sphere.Distance(leg.Origin.Lat, leg.Origin.Lon, flight[0].Lat, flight[0].Lon),
        Sphere.Distance(leg.Destination.Lat, leg.Destination.Lon, flight[^1].Lat, flight[^1].Lon));

    /// <summary>The way from airport to airport, and the part of it that nobody saw. Null when it would be no example for others.</summary>
    public static (Spot[] Line, float Unseen)? LineOf(Leg leg, IReadOnlyList<TrailPoint> flight)
    {
        if (flight.Count < 2 || leg.LengthNm < ShortestNm) return null;
        var (start, end) = Missed(leg, flight);
        if (Math.Max(start, end) > MayMiss(leg)) return null;

        Spot[] line = [Place(leg.Origin), .. flight.Select(point => new Spot((float)point.Lat, (float)point.Lon)), Place(leg.Destination)];
        var length = Lines.Length(line);
        if (length > leg.LengthNm * DetourPart + DetourNm) return null;
        var unseen = Math.Max(0, start - KnownWays.AirportNm) + Math.Max(0, end - KnownWays.AirportNm);
        for (var i = 1; i < flight.Count; i++)
        {
            if (flight[i].At - flight[i - 1].At > Silence && Lines.Distance(line[i], line[i + 1]) is > SilenceNm and var hole) unseen += hole;
        }
        var part = (float)(unseen / length);
        return part > MostUnseen ? null : (line, part);
    }

    private static Spot Place(Airport airport) => new((float)airport.Lat, (float)airport.Lon);
}
