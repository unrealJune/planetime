using System.Collections.Concurrent;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Ways;

/// <summary>A place that flights pass in about the same direction. Strung together, these are an air corridor.</summary>
/// <param name="Course">Which way they fly there.</param>
/// <param name="Flights">How many did, where one of last month counts half.</param>
/// <param name="Day">When the last of them did, in days since 1970.</param>
public readonly record struct Knot(float Lat, float Lon, float Course, float Flights, int Day);

/// <summary>
/// Where in the world airliners fly, whatever they come from and go to: learned only from where they were really seen. It
/// counts flights and knows nothing else about them.
/// </summary>
public sealed class Corridors(TimeProvider clock)
{
    /// <summary>Of one corridor, this far apart at the most, in nautical miles.</summary>
    internal const double AlongNm = 4, AsideNm = 3, TurnDeg = 20;
    private const double StepNm = 2;
    /// <summary>Between two reports further apart than this, it may have turned anywhere.</summary>
    private const double LongestGapNm = 60;
    private static readonly long LongestGap = (long)TimeSpan.FromMinutes(8).TotalMilliseconds;
    /// <summary>Lower down everybody turns for a runway.</summary>
    private const int LowFt = 8_000;

    internal const double CellDeg = 0.125;
    private const int Columns = 4096, MostInACell = 10;
    private const float HalfLifeDays = 30;

    private readonly ConcurrentDictionary<int, Knot[]> _cells = new();

    /// <summary>Goes up with everything that is learned.</summary>
    public long Changes { get; private set; }

    public int Count => _cells.Values.Sum(cell => cell.Length);
    public IEnumerable<Knot> All => _cells.Values.SelectMany(cell => cell);

    /// <summary>Where at least so many fly, with the older ones counted less as of today.</summary>
    public IEnumerable<Knot> Busy(float least)
    {
        var today = Today;
        return All.Select(knot => knot with { Flights = Weight(knot, today), Day = today }).Where(knot => knot.Flights >= least - 0.1f);
    }

    private int Today => (int)(clock.GetUtcNow().ToUnixTimeSeconds() / 86_400);

    public static float Weight(Knot knot, int today) => today <= knot.Day ? knot.Flights : knot.Flights * MathF.Pow(0.5f, (today - knot.Day) / HalfLifeDays);

    /// <summary>Takes note of where one flight was. Only one at a time may.</summary>
    public void Learn(IReadOnlyList<TrailPoint> flight)
    {
        var today = Today;
        Changes++;
        // One that circles has still passed only once.
        HashSet<(int, float, float)> passed = [];
        for (var i = 1; i < flight.Count; i++)
        {
            var (a, b) = (flight[i - 1], flight[i]);
            if (a.Altitude is null or < LowFt || b.Altitude is null or < LowFt || b.At - a.At > LongestGap) continue;
            var length = Sphere.Distance(a.Lat, a.Lon, b.Lat, b.Lon);
            if (length is < 0.5 or > LongestGapNm) continue;
            var course = Sphere.Bearing(a.Lat, a.Lon, b.Lat, b.Lon);
            for (var at = 0.0; at < length; at += StepNm)
            {
                var (lat, lon) = Sphere.Ahead(a.Lat, a.Lon, course, at);
                Pass(lat, lon, course, today, passed);
            }
        }
    }

    private void Pass(double lat, double lon, double course, int today, HashSet<(int, float, float)> passed)
    {
        var (best, slot, most, off) = (0, -1, double.PositiveInfinity, 0.0);
        var cells = Around(lat, lon, AlongNm);
        while (cells.Next(out var cell))
        {
            if (!_cells.TryGetValue(cell, out var knots)) continue;
            for (var i = 0; i < knots.Length; i++)
            {
                var turn = Sphere.Turn(course, knots[i].Course);
                if (turn > TurnDeg) continue;
                var (along, aside) = Offset(knots[i], lat, lon);
                if (Math.Abs(along) > AlongNm || Math.Abs(aside) > AsideNm) continue;
                var far = Math.Abs(along) / AlongNm + 2 * Math.Abs(aside) / AsideNm + turn / TurnDeg;
                if (far < most) (best, slot, most, off) = (cell, i, far, aside);
            }
        }
        if (slot < 0)
        {
            var home = CellOf(lat, lon);
            var knots = _cells.GetValueOrDefault(home) ?? [];
            var fresh = new Knot((float)lat, (float)lon, (float)course, 1, today);
            if (knots.Length < MostInACell) _cells[home] = [.. knots, fresh];
            else
            {
                var least = Enumerable.Range(0, knots.Length).MinBy(i => Weight(knots[i], today));
                if (Weight(knots[least], today) > 1.5) return;
                Knot[] changed = [.. knots];
                changed[least] = fresh;
                _cells[home] = changed;
            }
            passed.Add((home, fresh.Lat, fresh.Lon));
            return;
        }

        var knot = _cells[best][slot];
        if (!passed.Add((best, knot.Lat, knot.Lon))) return;
        var flights = Weight(knot, today) + 1;
        // Nobody flies in the very middle. It moves to one side only, so that they stay evenly apart along the way.
        var part = Math.Max(1 / flights, 0.02f);
        var (movedLat, movedLon) = Sphere.Ahead(knot.Lat, knot.Lon, knot.Course + (off > 0 ? 90 : -90), Math.Abs(off) * part);
        var turned = (float)((knot.Course + Sphere.TurnFrom(knot.Course, course) * part + 360) % 360);
        Knot[] next = [.. _cells[best]];
        next[slot] = new Knot((float)movedLat, (float)movedLon, turned, flights, today);
        _cells[best] = next;
        passed.Add((best, next[slot].Lat, next[slot].Lon));
    }

    /// <summary>Seen from a knot, how far ahead and how far to the right a place is.</summary>
    internal static (double Along, double Aside) Offset(Knot knot, double lat, double lon)
    {
        var (north, east) = ((lat - knot.Lat) * 60, Sphere.WrapLongitude(lon - knot.Lon) * 60 * Math.Cos(double.DegreesToRadians(lat)));
        var (sin, cos) = Math.SinCos(double.DegreesToRadians(knot.Course));
        return (north * cos + east * sin, east * cos - north * sin);
    }

    /// <summary>How a flight goes on from where it is, as others did who came by there. Null where nobody has.</summary>
    /// <param name="lat">Where it is.</param>
    /// <param name="lon">And its longitude.</param>
    /// <param name="track">Which way it is flying.</param>
    /// <param name="to">Where it will land, if that is known.</param>
    /// <param name="distanceNm">How far to look.</param>
    public Followed? Ahead(double lat, double lon, double track, Airport? to, double distanceNm)
    {
        var (line, part, _) = Walk(lat, lon, track, to, distanceNm);
        return part > 0 ? Follow(line, lat, lon) : null;
    }

    /// <summary>The whole way to where it will land. Null when corridors are too little of it to make a difference.</summary>
    public Followed? To(double lat, double lon, double track, Airport to)
    {
        var direct = Sphere.Distance(lat, lon, to.Lat, to.Lon);
        if (direct < LandingNm * 2) return null;
        var (line, part, arrived) = Walk(lat, lon, track, to, direct * LongestPart + LandingNm);
        return arrived && part >= LeastPart ? Follow(line, lat, lon) : null;
    }

    private static Followed Follow(List<Spot> line, double lat, double lon) => new(0, Lines.Simplify([.. line], 0.5, MostSpots), 0, 0, lat, lon);

    /// <summary>
    /// Step by step: where there are corridors, along them, and of several along the one that more flights take or that leads to
    /// where it is going. Elsewhere straight ahead, and towards the end straight there.
    /// </summary>
    private (List<Spot> Line, double Part, bool Arrived) Walk(double lat, double lon, double course, Airport? to, double distanceNm)
    {
        var today = Today;
        var (gone, along) = (0.0, 0.0);
        List<Spot> line = [new((float)lat, (float)lon)];
        while (gone < distanceNm)
        {
            var step = Math.Min(StrideNm, distanceNm - gone);
            var (aim, left) = (course, double.PositiveInfinity);
            if (to is not null)
            {
                (aim, left) = (Sphere.Bearing(lat, lon, to.Lat, to.Lon), Sphere.Distance(lat, lon, to.Lat, to.Lon));
                if (left < LandingNm)
                {
                    line.Add(new Spot((float)to.Lat, (float)to.Lon));
                    return (line, gone > 0 ? along / gone : 0, true);
                }
            }
            if (TurnOf(lat, lon, course, to is null ? null : aim, today) is { } turn)
            {
                course += turn;
                along += step;
            }
            // Far from there it follows the wind, or goes round a country.
            else if (to is not null) course += Sphere.TurnFrom(course, aim) * step / (step + (left > FarNm ? FarStraightenNm : StraightenNm));
            var (nextLat, nextLon) = Sphere.Ahead(lat, lon, course, step);
            // On a globe the course changes while it flies straight ahead.
            course = Sphere.Bearing(nextLat, nextLon, lat, lon) + 180;
            (lat, lon) = (nextLat, nextLon);
            line.Add(new Spot((float)lat, (float)lon));
            gone += step;
        }
        return (line, gone > 0 ? along / gone : 0, false);
    }

    /// <summary>How much to turn to go on like those who came by here. Null when hardly anybody did.</summary>
    private double? TurnOf(double lat, double lon, double course, double? aim, int today)
    {
        var (turned, sum) = (0.0, 0.0);
        var narrow = 60 * Math.Cos(double.DegreesToRadians(lat));
        var cells = Around(lat, lon, ReachNm);
        while (cells.Next(out var cell))
        {
            if (!_cells.TryGetValue(cell, out var knots)) continue;
            foreach (ref readonly var knot in knots.AsSpan())
            {
                if (knot.Flights < Enough - 0.1f) continue;
                var (up, right) = ((lat - knot.Lat) * 60, Sphere.WrapLongitude(lon - knot.Lon) * narrow);
                if (up * up + right * right > ReachNm * ReachNm) continue;
                var turn = Sphere.TurnFrom(course, knot.Course);
                if (Math.Abs(turn) > SharpestDeg) continue;
                var (sin, cos) = Math.SinCos(double.DegreesToRadians(knot.Course));
                var (ahead, aside) = (up * cos + right * sin, right * cos - up * sin);
                var off = aim is { } there ? Sphere.Turn(there, knot.Course) / 40 : 0;
                var weight = Math.Min(Weight(knot, today), MostWeight) * Math.Exp(-aside * aside / 8 - ahead * ahead / 30 - turn * turn / 100 - off * off);
                // Towards its middle, a little.
                turned += weight * (turn - aside);
                sum += weight;
            }
        }
        return sum > Faint ? turned / sum * 0.4 : null;
    }

    /// <summary>One flight may have gone round a storm.</summary>
    internal const int Enough = 2;
    private const double StrideNm = 4, ReachNm = 6, StraightenNm = 30, FarStraightenNm = 300, FarNm = 1_000, SharpestDeg = 35, MostWeight = 50, Faint = 0.5;
    private const double LandingNm = 30, LongestPart = 1.25, LeastPart = 0.2;
    private const int MostSpots = 60;

    /// <summary>How many cells there are in each row, so that all are about as wide.</summary>
    private static readonly int[] Widths = [.. Enumerable.Range(0, (int)(180 / CellDeg)).Select(row =>
        Math.Max(1, (int)(360 * Math.Cos(double.DegreesToRadians((row + 0.5) * CellDeg - 90)) / CellDeg)))];

    private static int CellOf(double lat, double lon)
    {
        var row = Math.Clamp((int)((lat + 90) / CellDeg), 0, Widths.Length - 1);
        return row * Columns + (int)((Sphere.WrapLongitude(lon) + 180) / 360 * Widths[row]) % Widths[row];
    }

    private static Cells Around(double lat, double lon, double reachNm) => new(lat, lon, reachNm / 60);

    /// <summary>The cells near a place, one after the other. Nothing is made for it, because there are so many steps to take.</summary>
    private struct Cells(double lat, double lon, double reach)
    {
        private readonly double _west = lon + 180 - reach / Math.Max(0.02, Math.Cos(double.DegreesToRadians(lat))), _wide = 2 * reach / Math.Max(0.02, Math.Cos(double.DegreesToRadians(lat)));
        private readonly int _lastRow = Math.Min(Widths.Length - 1, (int)((lat + reach + 90) / CellDeg));
        private int _row = Math.Max(0, (int)((lat - reach + 90) / CellDeg)) - 1, _column = 0, _last = -1;

        public bool Next(out int cell)
        {
            cell = 0;
            while (_column > _last)
            {
                if (++_row > _lastRow) return false;
                var width = Widths[_row];
                _column = (int)Math.Floor(_west / 360 * width);
                _last = Math.Min((int)Math.Floor((_west + _wide) / 360 * width), _column + width - 1);
            }
            var count = Widths[_row];
            cell = _row * Columns + (_column++ % count + count) % count;
            return true;
        }
    }

    // ---------------------------------------------------------------- over a restart

    /// <summary>Drops what was flown once and not again soon, what nobody flies any more, and the least of the rest when there is too much.</summary>
    public void Tidy()
    {
        var today = Today;
        bool Wanted(Knot knot) => Weight(knot, today) >= 0.5f && (knot.Flights >= Enough - 0.5f || today - knot.Day <= OnceDays);
        Keep(Wanted);
        if (Count <= Most) return;
        // The one that is left last is the busiest.
        var weights = All.Select(knot => Weight(knot, today)).Order().ToArray();
        var least = weights[weights.Length - Most * 9 / 10];
        var spare = Most * 9 / 10 - weights.Count(weight => weight > least);
        Keep(knot => Weight(knot, today) is var weight && (weight > least || (weight == least && spare-- > 0)));
    }

    private void Keep(Predicate<Knot> wanted)
    {
        foreach (var (cell, knots) in _cells)
        {
            var left = Array.FindAll(knots, wanted);
            if (left.Length == knots.Length) continue;
            Changes++;
            if (left.Length > 0) _cells[cell] = left;
            else _cells.TryRemove(cell, out _);
        }
    }

    public void Restore(IEnumerable<Knot> knots)
    {
        Changes++;
        foreach (var all in knots.GroupBy(knot => CellOf(knot.Lat, knot.Lon))) _cells[all.Key] = [.. all.Take(MostInACell)];
    }

    private const int OnceDays = 5;
    /// <summary>About 15 MB here and 2 on disk.</summary>
    internal const int Most = 300_000;
}
