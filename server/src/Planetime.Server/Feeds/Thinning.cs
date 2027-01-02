using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>Leaves out aircraft where there are too many to show, evenly over the map.</summary>
public static class Thinning
{
    private const int CellsAcross = 32;
    private const double BandFt = 1_000;

    /// <summary>
    /// Every cell of a grid gives its highest one, then every cell its second, until there are enough. So an empty sea and a
    /// small island stay as they are, and Europe has to do with less.
    /// </summary>
    public static IEnumerable<Aircraft> Thin(IReadOnlyCollection<Aircraft> aircraft, Bbox view, int most)
    {
        if (aircraft.Count <= most) return aircraft.OrderByDescending(Height);

        // Square on the screen, and fixed to the world: a grid that moves with the view would swap aircraft at every step.
        var size = 360 / Math.Pow(2, Math.Ceiling(Math.Log2(360 * CellsAcross / Math.Max(view.Width, 0.01))));
        return aircraft
            .GroupBy(each => ((int)Math.Floor(each.Lon / size), (int)Math.Floor(Northing(each.Lat) / size)))
            // Cruising aircraft are a few feet off their level, and would change places with every gust.
            .SelectMany(cell => cell.OrderByDescending(each => Math.Round(Height(each) / BandFt)).ThenBy(each => each.Hex, StringComparer.Ordinal).Select((each, rank) => (each, rank)))
            .OrderBy(pair => pair.rank).ThenByDescending(pair => Height(pair.each))
            .Take(most)
            .Select(pair => pair.each)
            .OrderByDescending(Height);
    }

    private static int Height(Aircraft aircraft) => aircraft.Altitude ?? (aircraft.OnGround ? -2000 : -1000);

    /// <summary>How far up the map a latitude is drawn, in degrees of longitude.</summary>
    private static double Northing(double lat) => double.RadiansToDegrees(Math.Asinh(Math.Tan(double.DegreesToRadians(Math.Clamp(lat, -85, 85)))));
}
