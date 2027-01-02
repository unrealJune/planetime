using Planetime.Server.Geo;

namespace Planetime.Server.Ways;

/// <summary>The corridors as somebody sees them on a map. Nothing is drawn while nobody looks.</summary>
public sealed class CorridorMap(Corridors corridors, TimeProvider clock)
{
    private static readonly TimeSpan GoodFor = TimeSpan.FromMinutes(15);
    /// <summary>As much as a phone draws without noticing. What is left out is the least busy.</summary>
    internal const int MostSpots = 12_000;
    /// <summary>No map is so large that it shows more than this from side to side.</summary>
    private const double Pixels = 2_000;

    private readonly Lock _gate = new();
    private volatile Drawing? _drawing;
    private Task? _redrawing;

    private sealed record Drawing(Lane[] Lanes, long Changes, DateTimeOffset At);

    /// <summary>What is in a view, the busiest first, and whether there is more.</summary>
    public (IReadOnlyList<Lane> Lanes, bool Truncated) In(Bbox view)
    {
        var tolerance = Math.Max(view.Width * Math.Cos(double.DegreesToRadians(view.CentreLat)), view.North - view.South) * 60 / Pixels;
        List<Lane> lanes = [];
        var spots = 0;
        foreach (var lane in Latest())
        {
            if (!IsIn(view, lane)) continue;
            var line = lane.Line.Length > 2 && tolerance > 0.3 ? Lines.Simplify(lane.Line, tolerance, lane.Line.Length) : lane.Line;
            if ((spots += line.Length) > MostSpots) return (lanes, true);
            lanes.Add(lane with { Line = line });
        }
        return (lanes, false);
    }

    private static bool IsIn(Bbox view, Lane lane)
    {
        var (south, west, north, east) = lane.Box;
        if (north < view.South || south > view.North) return false;
        return view.West <= view.East ? east >= view.West && west <= view.East : east >= view.West || west <= view.East;
    }

    /// <summary>The first one waits for it. After that, the old lines do until there are new ones.</summary>
    private Lane[] Latest()
    {
        if (_drawing is null)
        {
            lock (_gate) return (_drawing ??= Draw()).Lanes;
        }
        var drawing = _drawing;
        if (drawing.Changes == corridors.Changes || (drawing.Lanes.Length > 0 && clock.GetUtcNow() - drawing.At < GoodFor)) return drawing.Lanes;
        lock (_gate)
        {
            if (_redrawing is null or { IsCompleted: true }) _redrawing = Task.Run(() => _drawing = Draw());
        }
        return drawing.Lanes;
    }

    private Drawing Draw()
    {
        var changes = corridors.Changes;
        return new Drawing(CorridorLines.Draw(corridors), changes, clock.GetUtcNow());
    }
}
