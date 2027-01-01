using System.Globalization;

namespace Planetime.Server.Geo;

/// <summary>A viewport in degrees. It crosses the antimeridian when <c>West &gt; East</c>.</summary>
public readonly record struct Bbox(double West, double South, double East, double North)
{
    public double Width => West <= East ? East - West : East - West + 360;
    public double CentreLat => (South + North) / 2;
    public double CentreLon => Sphere.WrapLongitude(West + Width / 2);

    public static Bbox Around(double lat, double lon) => new(lon, lat, lon, lat);

    public bool Contains(double lat, double lon) =>
        lat >= South && lat <= North && (West <= East ? lon >= West && lon <= East : lon >= West || lon <= East);

    /// <summary>The furthest corner from a point; no circle round it is large enough when the box is half the world.</summary>
    public double Furthest(double lat, double lon)
    {
        if (Width >= 180) return double.PositiveInfinity;
        return Math.Max(
            Math.Max(Sphere.Distance(lat, lon, South, West), Sphere.Distance(lat, lon, South, East)),
            Math.Max(Sphere.Distance(lat, lon, North, West), Sphere.Distance(lat, lon, North, East)));
    }

    /// <summary>Reads <c>west,south,east,north</c>. Map libraries report longitudes beyond ±180 near the antimeridian; those wrap.</summary>
    public static bool TryParse(string? text, out Bbox box)
    {
        box = default;
        if (text is null || text.Length > 200) return false;
        var parts = text.Split(',');
        if (parts.Length != 4) return false;
        Span<double> n = stackalloc double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !double.IsFinite(n[i])) return false;
        }
        var (west, south, east, north) = (n[0], n[1], n[2], n[3]);
        if (south > north || south < -90 || north > 90 || Math.Abs(west) > 540 || Math.Abs(east) > 540) return false;
        box = east - west >= 360 ? new Bbox(-180, south, 180, north) : new Bbox(Sphere.WrapLongitude(west), south, Sphere.WrapLongitude(east), north);
        return true;
    }
}
