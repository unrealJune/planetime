namespace Planetime.Server.Geo;

/// <summary>
/// A net of circles over the whole world, for a view that is too large for one. It doesn't move with the view, so
/// panning brings in only what is new, and everyone who looks at a country shares the same ones.
/// </summary>
public static class Tiles
{
    /// <summary>How far a circle reaches beyond the square that it stands for, at the least. Nothing is missed between two.</summary>
    public const int MarginNm = 15;

    /// <summary>The circles that cover a view, from its middle outward.</summary>
    public static List<Circle> Over(Bbox view, int radiusNm)
    {
        // The largest square that fits into the circle.
        var side = (radiusNm - MarginNm) * Math.Sqrt(2) / 60;
        List<Circle> tiles = [];
        for (var row = (int)Math.Round(view.South / side); row <= (int)Math.Round(view.North / side); row++)
        {
            var lat = row * side;
            if (Math.Abs(lat) > 90) continue;
            // As many as the row needs where it is longest, which is its edge nearer to the equator.
            var count = (int)Math.Ceiling(360 * Math.Cos(double.DegreesToRadians(Math.Max(0, Math.Abs(lat) - side / 2))) / side);
            var step = 360.0 / count;
            var (first, last) = ((int)Math.Round(view.West / step), (int)Math.Round((view.West + view.Width) / step));
            for (var column = first; column <= Math.Min(last, first + count - 1); column++)
            {
                tiles.Add(new Circle(Math.Round(lat, 4), Math.Round(Sphere.WrapLongitude(column * step), 4), radiusNm));
            }
        }
        return [.. tiles.OrderBy(tile => Sphere.Distance(view.CentreLat, view.CentreLon, tile.Lat, tile.Lon))];
    }
}
