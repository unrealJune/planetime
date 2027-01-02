using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Ways;

namespace Planetime.Server.Feeds;

/// <summary>Where a flight is going, seen from its last position. Holds until the next report.</summary>
/// <param name="Destination">Null when nobody knows.</param>
/// <param name="Course">Straight to it.</param>
/// <param name="DistanceNm">Straight to it, or along the way that flights usually take.</param>
/// <param name="Usual">That way, when it is on one, or the corridor that it is in.</param>
public sealed record Way(Airport? Destination, double Course, double DistanceNm, Followed? Usual = null)
{
    public static readonly Way Unknown = new(null, 0, double.PositiveInfinity);
}

/// <summary>
/// Flies an aircraft on from where it was last reported: as flights on its route usually go where that is known, else along the
/// air corridor that it is in, else straight to its destination, else straight ahead.
/// It says nothing where a guess would be worth nothing, and never carries anybody over a border between two sources.
/// </summary>
public sealed class Estimates(Borders borders, Itineraries? itineraries = null, KnownWays? known = null, Corridors? corridors = null)
{
    /// <summary>
    /// A flight takes about two hours, so after half an hour one in four has landed and as many have set out that we don't
    /// know of. By then a guess is 20 to 40 nm off, which still looks right on a map of a country, and after an hour it is not.
    /// </summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);

    /// <summary>Nobody gets further than this in that time.</summary>
    public const int FurthestNm = FastestKnots / 2;
    public const int FastestKnots = 700;

    /// <summary>Whoever is slower is landing, or flies for fun and not straight ahead.</summary>
    private const int SlowestKnots = 150;

    /// <summary>Below this and coming down, it is on the ground before long, and the last miles are never straight.</summary>
    private const int LowFt = 10_000;
    private const double LowMinutes = 3;
    /// <summary>Coming down from higher, to a place that isn't known.</summary>
    private const double DescendingMinutes = 10;

    /// <summary>Further out than this, flights follow the wind or go round a country, and where they head says more than where they end.</summary>
    private const double StraightNm = 1_000;

    private const double ApproachNm = 40, ApproachKnots = 210, ArrivedNm = 3;
    private const double GainingMinutes = 10, ClimbingMinutes = 5;
    /// <summary>By then half of the turn towards the destination is done.</summary>
    private const double EaseNm = 20;
    /// <summary>A descent of three degrees, in feet for each nautical mile.</summary>
    private const double SlopeFt = 318;

    /// <summary>Whether it flies fast enough to be guessed at all.</summary>
    public static bool IsSlow(Aircraft aircraft) => aircraft.Track is null || aircraft.Speed is null or < SlowestKnots;

    /// <summary>Whether it is worth finding out where it is going.</summary>
    public static bool CanGuess(Aircraft last, long now) =>
        !last.OnGround && !IsSlow(last) && Minutes(last, now) <= (last is { Altitude: < LowFt, VerticalRate: < -300 } ? LowMinutes : Longest.TotalMinutes);

    /// <summary>Null when nobody has looked its route up yet. That is done meanwhile, and never waited for.</summary>
    public Way? WayOf(Aircraft last)
    {
        IReadOnlyList<Airport>? stops = null;
        if (last.Callsign is { } callsign && itineraries?.TryFind(callsign, out stops) == false) return null;
        bool IsUsual(Leg leg) => known?.Onward(leg, last.Lat, last.Lon, last.Track) is not null;
        var found = stops is null ? null : Legs.Choose(Legs.Of(stops), last, IsUsual);
        if (found is not { Likely: true } && known?.LegsOf(last.Callsign) is { Count: > 0 } seen) found = Legs.Choose(seen, last, IsUsual);
        var leg = found is (var likely, true) ? likely : null;
        if (leg is not null && known?.Onward(leg, last.Lat, last.Lon, last.Track) is { } usual) return To(leg.Destination, usual.RemainingNm, usual);

        var along = last.Track is { } track ? corridors?.Ahead(last.Lat, last.Lon, track, leg?.Destination, FurthestNm) : null;
        if (leg is not null && Sphere.Distance(last.Lat, last.Lon, leg.Destination.Lat, leg.Destination.Lon) is <= StraightNm and var distance) return To(leg.Destination, distance, along);
        return along is null ? Way.Unknown : Way.Unknown with { Usual = along };

        Way To(Airport to, double distance, Followed? way) => new(to, Sphere.Bearing(last.Lat, last.Lon, to.Lat, to.Lon), distance, way);
    }

    /// <summary>Whether a source may speak for an aircraft where it was last seen. One that stood in for another may not for long.</summary>
    public bool Owns(int source, Aircraft last) => borders.Of(last.Lat, last.Lon) >= source;

    /// <param name="last">As it was last reported.</param>
    /// <param name="source">Who reported it, as its place in the list of sources.</param>
    /// <param name="way">Where it is going.</param>
    /// <param name="now">The moment to guess for.</param>
    /// <returns>Null when it has probably landed, or nobody can tell.</returns>
    public Aircraft? At(Aircraft last, int source, Way way, long now)
    {
        if (!CanGuess(last, now)) return null;
        var minutes = Minutes(last, now);
        if (way.Destination is null && last.VerticalRate < -500 && minutes > DescendingMinutes) return null;

        var (flown, speed) = Fly(last, minutes, way.DistanceNm);
        if (flown > way.DistanceNm - ArrivedNm) return null;

        var track = last.Track!.Value;
        var turned = flown / (flown + EaseNm);
        var course = way.Destination is null ? track : track + Sphere.TurnFrom(track, way.Course) * turned;
        var (lat, lon) = Sphere.Ahead(last.Lat, last.Lon, course, flown);
        var ahead = way.Destination is { } to ? Sphere.Bearing(lat, lon, to.Lat, to.Lon) : 0;
        if (way.Usual is { } usual) (lat, lon, ahead) = usual.After(flown);

        // What a source leaves out over there, it leaves out on purpose.
        var home = borders.Of(lat, lon);
        if (home < source || home != borders.Of(last.Lat, last.Lon)) return null;

        var heading = flown < 0.1 ? track
            : way.Destination is not null || way.Usual is not null ? track + Sphere.TurnFrom(track, ahead) * (1 - (1 - turned) * (1 - turned))
            : Sphere.Bearing(lat, lon, last.Lat, last.Lon) + 180;
        var (altitude, rate) = Climb(last, minutes, way, way.DistanceNm - flown, speed);
        return last with
        {
            Lat = Math.Round(lat, 5),
            Lon = Math.Round(lon, 5),
            Track = Math.Round((heading + 360) % 360, 1) % 360,
            Speed = (int)Math.Round(speed),
            Altitude = altitude,
            VerticalRate = rate,
            PositionAt = now,
            EstimatedSince = last.PositionAt,
        };
    }

    private static double Minutes(Aircraft last, long now) => Math.Max(0, now - last.PositionAt) / 60_000.0;

    /// <summary>How far it has come, and how fast it is now: faster after a climb, and slow before landing.</summary>
    private static (double Nm, double Knots) Fly(Aircraft last, double minutes, double remaining)
    {
        var from = Math.Min(last.Speed!.Value, FastestKnots);
        var to = last.VerticalRate > 300 ? FlightDetails.Pace(last, remaining, from) : from;
        var gaining = Math.Min(minutes, GainingMinutes);
        var knots = from + (to - from) * gaining / GainingMinutes;
        var nm = ((from + knots) / 2 * gaining + to * (minutes - gaining)) / 60;

        var fast = Math.Max(0, remaining - ApproachNm);
        return nm <= fast || knots <= ApproachKnots ? (nm, knots) : (fast + (nm - fast) * ApproachKnots / knots, ApproachKnots);
    }

    /// <summary>It climbs or descends as it did for a few minutes and then stays level, until it has to come down to land.</summary>
    private static (int? Altitude, int? Rate) Climb(Aircraft last, double minutes, Way way, double remaining, double knots)
    {
        if (last.Altitude is not { } from) return (null, null);
        double rate = last.VerticalRate is { } reported && Math.Abs(reported) >= 200 ? Math.Clamp(reported, -3000, 3000) : 0;
        var top = last.Shape switch { "heavy" or "jet" or "regional" => 37_000, "turboprop" => 24_000, _ => 12_000 };
        var altitude = Math.Clamp(from + rate * Math.Min(minutes, ClimbingMinutes), Math.Min(from, 2_000), Math.Max(from, top));
        if (minutes > ClimbingMinutes) rate = 0;

        var slope = (way.Destination?.Elevation ?? 0) + remaining * SlopeFt;
        if (slope < altitude) (altitude, rate) = (slope, -knots / 60 * SlopeFt);
        return ((int)Math.Round(altitude / 100) * 100, (int)Math.Round(rate / 64) * 64);
    }
}
