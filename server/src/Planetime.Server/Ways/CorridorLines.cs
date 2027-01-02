using Planetime.Server.Geo;

namespace Planetime.Server.Ways;

/// <summary>A piece of a corridor to draw, in the direction of flight.</summary>
/// <param name="Line">At least two spots.</param>
/// <param name="Strength">How busy it is, from above 0 to 1, the busiest there are.</param>
public sealed record Lane(Spot[] Line, float Strength)
{
    public (float South, float West, float North, float East) Box { get; } =
        (Line.Min(spot => spot.Lat), Line.Min(spot => spot.Lon), Line.Max(spot => spot.Lat), Line.Max(spot => spot.Lon));
}

/// <summary>Strings knots together into lines for a map. Takes a while for the whole world, so it is done now and then.</summary>
public static class CorridorLines
{
    /// <summary>Two can share a way by chance. Between busier places, a line goes on through these, too.</summary>
    private const float Least = 3, Through = 2;
    /// <summary>From one knot to the next.</summary>
    private const double NearestNm = 2.5, FurthestNm = 13, AsideNm = 3, TurnDeg = 22;
    private const double ShortestNm = 30;
    /// <summary>Lines closer than this, in the same direction, are one on any map.</summary>
    private const double SameNm = 3.5;
    private const int Levels = 8;
    private const double ToleranceNm = 0.3;

    /// <summary>The busiest first.</summary>
    public static Lane[] Draw(Corridors corridors)
    {
        var knots = corridors.Busy(Through).OrderByDescending(knot => knot.Flights).ToArray();
        if (knots.Length == 0) return [];
        // Only the very busiest stand out otherwise.
        var most = Math.Log(Math.Max(Least * 2, knots[knots.Length / 200].Flights) / Least + 1);
        var net = new Net(knots);
        // Which line each one belongs to, and by which of its knots it is drawn.
        var taken = new (int Line, int By)[knots.Length];
        Array.Fill(taken, (-1, -1));
        List<Lane> lanes = [];
        for (var seed = 0; seed < knots.Length; seed++)
        {
            if (knots[seed].Flights < Least - 0.1f) break;
            if (taken[seed].Line >= 0) continue;
            taken[seed] = (seed, seed);
            List<int> chain = [seed];
            Extend(chain, knots, net, taken, seed, back: false);
            chain.Reverse();
            Extend(chain, knots, net, taken, seed, back: true);
            chain.Reverse();
            if (Lines.Length([.. chain.Select(i => Place(knots[i]))]) < ShortestNm) continue;
            Cut(chain, knots, most, lanes);
        }
        return [.. lanes.OrderByDescending(lane => lane.Strength)];
    }

    private static Spot Place(Knot knot) => new(knot.Lat, knot.Lon);

    private static void Extend(List<int> chain, Knot[] knots, Net net, (int Line, int By)[] taken, int line, bool back)
    {
        while (true)
        {
            var at = knots[chain[^1]];
            var (best, most) = (-1, 0.0);
            foreach (var i in net.Near(at.Lat, at.Lon, FurthestNm))
            {
                if (taken[i].Line == line) continue;
                var other = knots[i];
                var turn = Sphere.Turn(at.Course, other.Course);
                if (turn > TurnDeg) continue;
                var (along, aside) = Corridors.Offset(at, other.Lat, other.Lon);
                if (back) along = -along;
                if (along is < NearestNm or > FurthestNm || Math.Abs(aside) > AsideNm + along * 0.2) continue;
                var fit = Math.Min(other.Flights, at.Flights * 2) * Math.Exp(-aside * aside / 6 - turn * turn / 200 - Math.Pow((along - 6) / 5, 2));
                if (fit > most) (best, most) = (i, fit);
            }
            if (best < 0) return;
            if (taken[best].By is >= 0 and var met)
            {
                // It ends on the line that it meets, and not beside it.
                chain.Add(met);
                return;
            }
            chain.Add(best);
            taken[best] = (line, best);
            // What runs along right beside it would be drawn twice.
            var here = knots[best];
            foreach (var i in net.Near(here.Lat, here.Lon, SameNm + 2))
            {
                if (taken[i].Line >= 0 || Sphere.Turn(here.Course, knots[i].Course) > 15) continue;
                var (along, aside) = Corridors.Offset(here, knots[i].Lat, knots[i].Lon);
                if (Math.Abs(along) <= 5 && Math.Abs(aside) <= SameNm) taken[i] = (line, best);
            }
        }
    }

    /// <summary>A corridor gets busier where others join it. Each piece is as strong all along.</summary>
    private static void Cut(List<int> chain, Knot[] knots, double most, List<Lane> lanes)
    {
        int Level(int at)
        {
            var (from, to) = (Math.Max(0, at - 4), Math.Min(chain.Count - 1, at + 4));
            var mean = 0.0;
            for (var i = from; i <= to; i++) mean += Math.Log(knots[chain[i]].Flights / Least + 1);
            return Math.Clamp((int)Math.Ceiling(mean / (to - from + 1) / most * Levels), 1, Levels);
        }

        var line = chain.Select(i => Place(knots[i])).ToArray();
        // Each knot is off by a little, and a line through them all would tremble.
        var smooth = line.ToArray();
        for (var i = 1; i < line.Length - 1; i++)
        {
            if (Math.Abs(line[i - 1].Lon - line[i + 1].Lon) < 180) smooth[i] = new((line[i - 1].Lat + 2 * line[i].Lat + line[i + 1].Lat) / 4, (line[i - 1].Lon + 2 * line[i].Lon + line[i + 1].Lon) / 4);
        }
        var (start, level) = (0, Level(0));
        for (var i = 1; i < chain.Count; i++)
        {
            var next = Level(i);
            var jump = Math.Abs(smooth[i].Lon - smooth[i - 1].Lon) > 180;
            if (i < chain.Count - 1 && next == level && !jump) continue;
            var end = jump ? i - 1 : i;
            if (end > start) lanes.Add(new Lane(Lines.Simplify(smooth.AsSpan(start, end - start + 1), ToleranceNm, 200), (float)level / Levels));
            (start, level) = (i, next);
        }
    }

    /// <summary>Finds what is near without looking at everything.</summary>
    private sealed class Net
    {
        private const double Deg = 0.25;
        private readonly Dictionary<(int, int), List<int>> _cells = [];

        public Net(Knot[] knots)
        {
            for (var i = 0; i < knots.Length; i++)
            {
                var key = ((int)Math.Floor(knots[i].Lat / Deg), (int)Math.Floor(knots[i].Lon / Deg));
                if (!_cells.TryGetValue(key, out var cell)) _cells[key] = cell = [];
                cell.Add(i);
            }
        }

        public IEnumerable<int> Near(double lat, double lon, double reachNm)
        {
            var (high, wide) = (reachNm / 60, reachNm / 60 / Math.Max(0.05, Math.Cos(double.DegreesToRadians(lat))));
            for (var row = (int)Math.Floor((lat - high) / Deg); row <= (int)Math.Floor((lat + high) / Deg); row++)
            {
                for (var column = (int)Math.Floor((lon - wide) / Deg); column <= (int)Math.Floor((lon + wide) / Deg); column++)
                {
                    var wrapped = ((column + 720) % 1440 + 1440) % 1440 - 720;
                    if (!_cells.TryGetValue((row, wrapped), out var cell)) continue;
                    foreach (var i in cell) yield return i;
                }
            }
        }
    }
}
