using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Flights;

public sealed record Leg(Airport Origin, Airport Destination)
{
    public double LengthNm { get; } = Sphere.Distance(Origin.Lat, Origin.Lon, Destination.Lat, Destination.Lon);
}

/// <summary>A callsign's route can be a day's work (CVG-MCO-CVG). This finds the leg an aircraft is on, from where it is and what it is doing.</summary>
public static class Legs
{
    /// <summary>Up to here a leg explains the aircraft well.</summary>
    private const double Fits = 0.8;

    /// <summary>The next-best leg has to explain it this much worse.</summary>
    private const double ClearlyBetter = 0.6;

    /// <summary>From here on, the aircraft is not flying that leg at all.</summary>
    public const double Absurd = 3;

    public static IEnumerable<Leg> Of(IReadOnlyList<Airport> route) => route.Zip(route.Skip(1), (from, to) => new Leg(from, to));

    /// <param name="legs">The ones it may be.</param>
    /// <param name="aircraft">Where it is.</param>
    /// <param name="isUsual">Whether flights on a leg usually come along there. Some go far round a country.</param>
    public static (Leg Leg, bool Likely)? Choose(IEnumerable<Leg> legs, Aircraft aircraft, Func<Leg, bool>? isUsual = null)
    {
        var ranked = legs
            .Where(leg => leg.LengthNm > 5)
            .Distinct()
            .Select(leg => (leg, misfit: Misfit(leg, aircraft) is var misfit && misfit > Fits && isUsual?.Invoke(leg) == true ? Fits : misfit))
            .OrderBy(pair => pair.misfit)
            .Take(2)
            .ToList();
        if (ranked.Count == 0 || ranked[0].misfit >= Absurd) return null;

        var clear = ranked.Count == 1 || ranked[1].misfit - ranked[0].misfit >= ClearlyBetter;
        return (ranked[0].leg, clear && ranked[0].misfit <= Fits);
    }

    /// <summary>How badly a leg explains an aircraft: 0 is perfect, 1 is at the edge of plausible.</summary>
    public static double Misfit(Leg leg, Aircraft aircraft)
    {
        var (origin, destination) = (leg.Origin, leg.Destination);
        // Weather and airways bend a route in proportion to its length, and the longest go round whole countries.
        var aside = Sphere.DistanceToSegment(aircraft.Lat, aircraft.Lon, origin.Lat, origin.Lon, destination.Lat, destination.Lon)
            / Math.Max(40, leg.LengthNm * (0.1 + 0.1 * Between(1500, 4000, leg.LengthNm)));

        var flown = Sphere.Distance(aircraft.Lat, aircraft.Lon, origin.Lat, origin.Lon);
        var ahead = Sphere.Distance(aircraft.Lat, aircraft.Lon, destination.Lat, destination.Lon);
        // Close to an airport, aircraft turn for runways: climbing or descending says more than the heading does.
        var vicinity = Math.Min(60, leg.LengthNm / 4);
        if (ahead < vicinity) return aside + Arriving(aircraft, destination);

        var turn = aircraft.Track is { } track ? Sphere.Turn(track, Sphere.Bearing(aircraft.Lat, aircraft.Lon, destination.Lat, destination.Lon)) : (double?)null;
        if (flown < vicinity) return aside + Departing(aircraft, origin) + (turn ?? 0) / 360;
        // With an ocean still to cross, it heads for the wind or for a way round, and not yet for the airport.
        var leeway = 25 + 30 * Between(1000, 3000, ahead);
        return aside + (turn is { } off ? Math.Max(0, off - leeway) / 45 : 0.5);
    }

    /// <summary>0 up to <paramref name="from"/>, 1 from <paramref name="to"/> on, and even in between.</summary>
    private static double Between(double from, double to, double value) => Math.Clamp((value - from) / (to - from), 0, 1);

    private static double Arriving(Aircraft aircraft, Airport destination)
    {
        if (aircraft.OnGround) return 0;
        if (aircraft.VerticalRate > 400) return 2;
        if (aircraft.VerticalRate < -400) return 0;
        // Level: normal on approach, strange at cruising height over the destination.
        return Height(aircraft, destination) < 15_000 ? 0.1 : 0.5;
    }

    private static double Departing(Aircraft aircraft, Airport origin)
    {
        if (aircraft.OnGround) return 0;
        if (aircraft.VerticalRate < -400) return 2;
        if (aircraft.VerticalRate > 400) return 0;
        return Height(aircraft, origin) < 6_000 ? 0.4 : 0.2;
    }

    private static int Height(Aircraft aircraft, Airport airport) => (aircraft.Altitude ?? 10_000) - (airport.Elevation ?? 0);
}
