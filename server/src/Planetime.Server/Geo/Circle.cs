namespace Planetime.Server.Geo;

/// <summary>What one upstream request asks for.</summary>
public readonly record struct Circle(double Lat, double Lon, int RadiusNm)
{
    // Requests cost the same whatever their radius, so the smallest is already generous:
    // zooming and panning inside it costs nothing.
    private static readonly int[] Sizes = [50, 100, 175, 250];

    public bool Covers(Bbox view) => view.Furthest(Lat, Lon) <= RadiusNm;

    public bool Contains(double lat, double lon) => Sphere.Distance(Lat, Lon, lat, lon) <= RadiusNm;

    /// <summary>
    /// The circle for a viewport: a little larger than it, and snapped to a grid so that people looking at
    /// nearly the same place get exactly the same one. A viewport too big for the largest gets that one, in its middle.
    /// </summary>
    public static Circle For(Bbox view, int largest)
    {
        foreach (var size in Sizes.Where(size => size < largest).Append(largest))
        {
            var circle = Snap(view.CentreLat, view.CentreLon, size, gridNm: size * 0.2);
            if (view.Furthest(circle.Lat, circle.Lon) <= size * 0.95) return circle;
        }
        return Snap(view.CentreLat, view.CentreLon, largest, gridNm: 15);
    }

    /// <summary>Whether this circle does for a viewport that no circle could cover.</summary>
    public bool StandsInFor(Circle wanted) => RadiusNm >= wanted.RadiusNm && Sphere.Distance(Lat, Lon, wanted.Lat, wanted.Lon) <= wanted.RadiusNm * 0.1;

    private static Circle Snap(double lat, double lon, int radius, double gridNm)
    {
        var step = gridNm / 60;
        var row = Math.Clamp(Math.Round(lat / step) * step, -90, 90);
        var column = step / Math.Max(0.05, Math.Cos(double.DegreesToRadians(row)));
        return new Circle(Math.Round(row, 4), Math.Round(Sphere.WrapLongitude(Math.Round(lon / column) * column), 4), radius);
    }
}
