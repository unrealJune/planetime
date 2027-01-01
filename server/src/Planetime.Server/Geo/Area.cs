namespace Planetime.Server.Geo;

/// <summary>A part of the world, drawn as outlines of longitudes and latitudes. None of them may cross the antimeridian.</summary>
public sealed class Area(params (double Lon, double Lat)[][] outlines)
{
    public bool Contains(double lat, double lon) => outlines.Any(outline => Inside(outline, lat, lon));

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
