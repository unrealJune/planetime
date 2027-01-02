namespace Planetime.Server.Geo;

/// <summary>A place in 8 bytes, good to a few meters.</summary>
public readonly record struct Spot(float Lat, float Lon);

/// <summary>Arithmetic on lines over the globe. Between two spots, a line is the shortest way.</summary>
public static class Lines
{
    /// <summary>On pieces up to this long the globe is as good as flat, and the difference is a fraction of a mile.</summary>
    private const double FlatNm = 120;

    public static double Length(ReadOnlySpan<Spot> line)
    {
        var length = 0.0;
        for (var i = 1; i < line.Length; i++) length += Distance(line[i - 1], line[i]);
        return length;
    }

    public static double Distance(Spot a, Spot b) => Sphere.Distance(a.Lat, a.Lon, b.Lat, b.Lon);

    /// <summary>Leaves out spots that the line between the others passes anyway.</summary>
    /// <param name="line">At least two spots. The first and the last stay.</param>
    /// <param name="toleranceNm">How far it may pass from the ones left out. Grows until no more than <paramref name="most"/> are left.</param>
    /// <param name="most">At least two.</param>
    public static Spot[] Simplify(ReadOnlySpan<Spot> line, double toleranceNm, int most)
    {
        var keep = new bool[line.Length];
        while (true)
        {
            Array.Clear(keep);
            keep[0] = keep[^1] = true;
            Split(line, keep, 0, line.Length - 1, toleranceNm);
            var left = keep.Count(each => each);
            if (left > most)
            {
                toleranceNm *= 1.5;
                continue;
            }
            var simple = new Spot[left];
            for (int i = 0, next = 0; i < line.Length; i++)
            {
                if (keep[i]) simple[next++] = line[i];
            }
            return simple;
        }
    }

    private static void Split(ReadOnlySpan<Spot> line, bool[] keep, int from, int to, double toleranceNm)
    {
        while (true)
        {
            var (furthest, distance) = (-1, toleranceNm);
            for (var i = from + 1; i < to; i++)
            {
                var aside = Sphere.DistanceToSegment(line[i].Lat, line[i].Lon, line[from].Lat, line[from].Lon, line[to].Lat, line[to].Lon);
                if (aside > distance) (furthest, distance) = (i, aside);
            }
            if (furthest < 0) return;
            keep[furthest] = true;
            Split(line, keep, from, furthest, toleranceNm);
            from = furthest;
        }
    }

    /// <summary>The place on a line that is nearest to another: the piece it is on, how far into that, and how far away it is.</summary>
    public static (int Piece, double IntoNm, double AsideNm) Nearest(ReadOnlySpan<Spot> line, double lat, double lon)
    {
        var (piece, into, aside) = (0, 0.0, double.PositiveInfinity);
        var narrow = Math.Cos(double.DegreesToRadians(lat));
        for (var i = 1; i < line.Length; i++)
        {
            var (a, b) = (line[i - 1], line[i]);
            var (ay, by) = ((a.Lat - lat) * 60, (b.Lat - lat) * 60);
            var (ax, bx) = (Sphere.WrapLongitude(a.Lon - lon) * 60 * narrow, Sphere.WrapLongitude(b.Lon - lon) * 60 * narrow);
            var (dx, dy) = (bx - ax, by - ay);
            var squared = dx * dx + dy * dy;
            double along, off;
            if (squared <= FlatNm * FlatNm)
            {
                var t = squared < 1e-9 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / squared, 0, 1);
                (along, off) = (t * Math.Sqrt(squared), Math.Sqrt(Square(ax + t * dx) + Square(ay + t * dy)));
            }
            else
            {
                (along, off) = Sphere.Along(lat, lon, a.Lat, a.Lon, b.Lat, b.Lon);
            }
            if (off < aside) (piece, into, aside) = (i - 1, along, off);
        }
        return (piece, into, aside);
    }

    /// <summary>Goes on along a line from a place on it, and stops at its end.</summary>
    public static (double Lat, double Lon, double Course) Onward(ReadOnlySpan<Spot> line, int piece, double intoNm, double distanceNm)
    {
        var left = intoNm + distanceNm;
        while (true)
        {
            var (a, b) = (line[piece], line[piece + 1]);
            var length = Distance(a, b);
            if (left <= length || piece == line.Length - 2)
            {
                var (lat, lon) = Sphere.Ahead(a.Lat, a.Lon, Sphere.Bearing(a.Lat, a.Lon, b.Lat, b.Lon), Math.Min(left, length));
                // Seen from where it is, because the course changes on the way. At the very end there is nothing left to aim at.
                var course = length - left > 0.1 ? Sphere.Bearing(lat, lon, b.Lat, b.Lon) : (Sphere.Bearing(b.Lat, b.Lon, a.Lat, a.Lon) + 180) % 360;
                return (lat, lon, course);
            }
            left -= length;
            piece++;
        }
    }

    private static double Square(double value) => value * value;
}
