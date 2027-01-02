namespace Planetime.Server.Geo;

/// <summary>A part of the world, drawn as outlines of longitudes and latitudes. None of them may cross the antimeridian.</summary>
public sealed class Area(params (double Lon, double Lat)[][] outlines)
{
    // Most places are nowhere near, and this is asked for every aircraft in the world.
    private readonly (Bbox Around, (double Lon, double Lat)[] Outline)[] _parts = [.. outlines.Select(outline =>
        (new Bbox(outline.Min(point => point.Lon), outline.Min(point => point.Lat), outline.Max(point => point.Lon), outline.Max(point => point.Lat)), outline))];

    public bool Contains(double lat, double lon)
    {
        foreach (var (around, outline) in _parts)
        {
            if (around.Contains(lat, lon) && Inside(outline, lat, lon)) return true;
        }
        return false;
    }

    /// <summary>A line from the point to the east crosses the outline an odd number of times when it starts inside.</summary>
    private static bool Inside((double Lon, double Lat)[] outline, double lat, double lon)
    {
        var inside = false;
        var from = outline[^1];
        foreach (var to in outline)
        {
            if (from.Lat > lat != to.Lat > lat && lon < from.Lon + (lat - from.Lat) / (to.Lat - from.Lat) * (to.Lon - from.Lon)) inside = !inside;
            from = to;
        }
        return inside;
    }
}
