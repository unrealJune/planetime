using System.Collections.Concurrent;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Ways;

/// <summary>From one airport to another, by their codes.</summary>
public readonly record struct Pair(string From, string To);

/// <summary>One way that flights take from an airport to another. It says nothing about which ones.</summary>
/// <param name="Line">From airport to airport.</param>
/// <param name="Flights">How many took it.</param>
/// <param name="Day">When the last of them did, in days since 1970.</param>
/// <param name="Unseen">The part of it that nobody saw, 0 to 1: an ocean, or the first miles.</param>
public sealed record KnownWay(Spot[] Line, int Flights, int Day, float Unseen);

/// <summary>Where a callsign has gone, for one that the free routes don't know.</summary>
public readonly record struct Habit(string From, string To, int Flights, int Day);

/// <summary>
/// The ways that flights between two airports usually take, learned from those that were seen here. There are far fewer pairs
/// of airports than flights, so after some days this knows most of them, and a flight can be drawn and guessed without asking
/// anybody. Only airline flights are in it, and no aircraft.
/// </summary>
public sealed class KnownWays(Airports airports, TimeProvider clock)
{
    /// <summary>One flight may have gone round a storm. What two have done is a way.</summary>
    public const int Enough = 2;

    private const int MostWaysOfAPair = 6;
    private const int MostHabitsOfACallsign = 4;
    private const int MostSpots = 48;
    /// <summary>A line may pass this far from where somebody flew. The aircraft's own symbol covers more on most maps.</summary>
    private const double ToleranceNm = 1;

    /// <summary>Together about 30 MB when every line is as long as usual. Whatever was not flown for longest goes first.</summary>
    private const int MostWays = 120_000, MostSpotsOfAll = 2_000_000, MostCallsigns = 50_000;
    /// <summary>Airlines change their plans twice a year.</summary>
    private const int KeepWayDays = 200, KeepHabitDays = 60;
    private const double HalfLifeDays = 30;

    /// <summary>Around an airport everybody turns for the runway in use, so a way is not told by what is flown there.</summary>
    internal const double AirportNm = 30;

    private readonly ConcurrentDictionary<Pair, KnownWay[]> _ways = new();
    private readonly ConcurrentDictionary<string, Habit[]> _habits = new();

    public int Pairs => _ways.Count;
    public int Callsigns => _habits.Count;
    /// <summary>Goes up with everything that is learned.</summary>
    public long Changes { get; private set; }

    private int Today => (int)(clock.GetUtcNow().ToUnixTimeSeconds() / 86_400);

    public IReadOnlyList<KnownWay> Of(string from, string to) => _ways.GetValueOrDefault(new Pair(from, to)) ?? [];

    /// <summary>
    /// Flights on the same way are this close to each other, in nautical miles: controllers send them straight to somewhere
    /// else, and winds decide the rest on a long one.
    /// </summary>
    internal static double Width(double lengthNm) => Math.Clamp(8 + lengthNm * 0.01, 8, 30);

    // ---------------------------------------------------------------- learning. Only one at a time does.

    /// <summary>Takes note of the way of one flight that is over. Returns whether it was good for that.</summary>
    /// <param name="leg">Where it went.</param>
    /// <param name="trail">Where it was seen, in the air.</param>
    public bool Learn(Leg leg, IReadOnlyList<TrailPoint> trail)
    {
        if (Flown.LineOf(leg, trail) is not var (line, unseen)) return false;
        Add(new Pair(leg.Origin.Icao, leg.Destination.Icao), new KnownWay(Lines.Simplify(line, ToleranceNm, MostSpots), 1, Today, unseen));
        return true;
    }

    private void Add(Pair pair, KnownWay flown)
    {
        Changes++;
        List<KnownWay> ways = [.. _ways.GetValueOrDefault(pair) ?? []];
        var width = Width(Lines.Distance(flown.Line[0], flown.Line[^1]));
        var (same, nearest) = (-1, width);
        for (var i = 0; i < ways.Count; i++)
        {
            if (Apart(ways[i].Line, flown.Line) is var off && off <= nearest) (same, nearest) = (i, off);
        }
        if (same >= 0)
        {
            var old = ways[same];
            // The newest one, because airways and habits change, unless less of it was seen.
            var better = flown.Unseen <= old.Unseen + 0.05f;
            ways[same] = new KnownWay(better ? flown.Line : old.Line, Math.Min(old.Flights + flown.Flights, 60_000), Math.Max(old.Day, flown.Day), better ? flown.Unseen : old.Unseen);
        }
        else
        {
            ways.Add(flown);
            if (ways.Count > MostWaysOfAPair) ways.RemoveAt(Enumerable.Range(0, ways.Count - 1).MinBy(index => Weight(ways[index], flown.Day)));
        }
        _ways[pair] = [.. ways];
    }

    /// <summary>How far two ways are from each other where that is most, away from the airports.</summary>
    private static double Apart(Spot[] known, Spot[] flown)
    {
        var length = Lines.Length(flown);
        var step = Math.Max(10, length / 40);
        var most = 0.0;
        for (var at = AirportNm; at < length - AirportNm; at += step)
        {
            var (lat, lon, _) = Lines.Onward(flown, 0, 0, at);
            most = Math.Max(most, Lines.Nearest(known, lat, lon).AsideNm);
        }
        return most;
    }

    /// <summary>Takes note of where a callsign went.</summary>
    /// <param name="callsign">An airline's. Any other can name a person's own aircraft.</param>
    /// <param name="leg">Where it went.</param>
    public void LearnCallsign(string callsign, Leg leg)
    {
        Changes++;
        var (from, to) = (leg.Origin.Icao, leg.Destination.Icao);
        var habits = (_habits.GetValueOrDefault(callsign) ?? []).OrderByDescending(habit => habit.Day).ToList();
        var same = habits.FindIndex(habit => habit.From == from && habit.To == to);
        var flights = same < 0 ? 0 : habits[same].Flights;
        if (same >= 0) habits.RemoveAt(same);
        _habits[callsign] = [new Habit(from, to, flights + 1, Today), .. habits.Take(MostHabitsOfACallsign - 1)];
    }

    /// <summary>Drops what has not been flown for long, and the oldest of the rest when there is too much.</summary>
    public void Tidy()
    {
        var today = Today;
        Keep(_ways, way => today - way.Day <= KeepWayDays);
        Keep(_habits, habit => today - habit.Day <= KeepHabitDays);

        var (ways, spots) = (_ways.Values.Sum(all => all.Length), _ways.Values.Sum(all => all.Sum(way => (long)way.Line.Length)));
        if (ways > MostWays || spots > MostSpotsOfAll)
        {
            var part = 0.9 * Math.Min((double)MostWays / ways, (double)MostSpotsOfAll / spots);
            var weights = _ways.Values.SelectMany(all => all).Select(way => Weight(way, today)).Order().ToList();
            var least = weights[(int)((1 - part) * (weights.Count - 1))];
            Keep(_ways, way => Weight(way, today) > least);
        }
        if (_habits.Count > MostCallsigns)
        {
            foreach (var (callsign, _) in _habits.OrderBy(pair => pair.Value.Max(habit => habit.Day)).Take(_habits.Count - MostCallsigns * 9 / 10)) _habits.TryRemove(callsign, out _);
        }
    }

    private static void Keep<TKey, TValue>(ConcurrentDictionary<TKey, TValue[]> all, Predicate<TValue> wanted) where TKey : notnull
    {
        foreach (var (key, values) in all)
        {
            if (Array.TrueForAll(values, wanted)) continue;
            if (Array.FindAll(values, wanted) is { Length: > 0 } left) all[key] = left;
            else all.TryRemove(key, out _);
        }
    }

    private static double Weight(KnownWay way, int today) => way.Flights * Math.Pow(0.5, Math.Max(0, today - way.Day) / HalfLifeDays);

    // ---------------------------------------------------------------- knowing

    /// <summary>Where a callsign goes, as far as that was seen more than once.</summary>
    public IReadOnlyList<Leg> LegsOf(string? callsign)
    {
        if (callsign is null || !_habits.TryGetValue(callsign, out var habits)) return [];
        return [.. habits.Where(habit => habit.Flights >= Enough)
            .Select(habit => airports.Find(habit.From) is { } from && airports.Find(habit.To) is { } to ? new Leg(from, to) : null).OfType<Leg>()];
    }

    /// <summary>How flights usually go on from somewhere on a leg. Null when nobody goes along there.</summary>
    /// <param name="leg">Which leg.</param>
    /// <param name="lat">Where one of them is now.</param>
    /// <param name="lon">And its longitude.</param>
    /// <param name="track">Where it is heading, if that is known.</param>
    public Followed? Onward(Leg leg, double lat, double lon, double? track) => Follow(leg, lat, lon, track, back: false);

    /// <summary>The same way back to where they come from, for a flight that was first seen somewhere on the leg.</summary>
    public Followed? Back(Leg leg, double lat, double lon, double? track) => Follow(leg, lat, lon, track, back: true);

    private Followed? Follow(Leg leg, double lat, double lon, double? track, bool back)
    {
        if (!_ways.TryGetValue(new Pair(leg.Origin.Icao, leg.Destination.Icao), out var ways)) return null;
        var (from, to) = (leg.Origin, leg.Destination);
        var toGo = back ? Sphere.Distance(lat, lon, from.Lat, from.Lon) : Sphere.Distance(lat, lon, to.Lat, to.Lon);
        if (toGo < AirportNm / 2) return null;

        var width = Width(leg.LengthNm);
        // Climbing out it has yet to turn, and may still take any of them.
        var vicinity = !back && Sphere.Distance(lat, lon, from.Lat, from.Lon) < AirportNm;
        var today = Today;
        var (best, most, piece, into) = ((KnownWay?)null, 0.0, 0, 0.0);
        foreach (var way in ways)
        {
            if (way.Flights < Enough) continue;
            var (nearest, intoNm, aside) = Lines.Nearest(way.Line, lat, lon);
            if (aside > width && !vicinity) continue;
            var fit = Weight(way, today) * Math.Exp(-2 * aside / width * aside / width);
            if (!vicinity && track is { } heading)
            {
                var turn = Sphere.Turn(heading, Lines.Onward(way.Line, nearest, intoNm, 0).Course);
                if (turn > 60) continue;
                fit *= Math.Exp(-turn / 20 * turn / 20);
            }
            if (fit > most) (best, most, piece, into) = (way, fit, nearest, intoNm);
        }
        if (best is null) return null;
        if (!back) return new Followed(best.Flights, best.Line, piece, into, lat, lon);

        Spot[] reversed = [.. best.Line];
        Array.Reverse(reversed);
        return new Followed(best.Flights, reversed, reversed.Length - 2 - piece, Lines.Distance(best.Line[piece], best.Line[piece + 1]) - into, lat, lon);
    }

    // ---------------------------------------------------------------- over a restart

    public (KeyValuePair<Pair, KnownWay[]>[] Ways, KeyValuePair<string, Habit[]>[] Habits) Everything() => ([.. _ways], [.. _habits]);

    public void Restore(IEnumerable<(Pair Pair, KnownWay[] Ways)> ways, IEnumerable<(string Callsign, Habit[] Habits)> habits)
    {
        // The airports' own text, so that not every pair has a copy.
        string? Own(string code) => airports.Find(code) is { } airport && airport.Icao == code ? airport.Icao : null;
        foreach (var (pair, all) in ways)
        {
            if (Own(pair.From) is { } from && Own(pair.To) is { } to) _ways.TryAdd(new Pair(from, to), all);
        }
        foreach (var (callsign, all) in habits)
        {
            Habit[] known = [.. all.Select(habit => Own(habit.From) is { } from && Own(habit.To) is { } to ? habit with { From = from, To = to } : default).Where(habit => habit.From is not null)];
            if (known.Length > 0) _habits.TryAdd(callsign, known);
        }
    }
}

/// <summary>
/// An aircraft on a usual way. It is rarely in the middle of it, and comes closer little by little instead of jumping there.
/// </summary>
public sealed class Followed
{
    /// <summary>After this distance about a third of what it is off is left.</summary>
    private const double EaseNm = 60;
    private const int MostPoints = 60;
    /// <summary>A long straight piece is drawn in parts, so that it bends with the globe.</summary>
    private const double LongestPieceNm = 100;
    private static readonly double[] Easing = [10, 25, 45, 70, 110, 160];

    private readonly Spot[] _line;
    private readonly int _piece;
    private readonly double _into, _lat, _lon, _north, _east, _aside;

    internal Followed(int flights, Spot[] line, int piece, double into, double lat, double lon)
    {
        (Flights, _line, _piece, _into, _lat, _lon) = (flights, line, piece, into, lat, lon);
        RemainingNm = Lines.Length(line.AsSpan(piece)) - into;
        LengthNm = Lines.Length(line);
        var (onLat, onLon, _) = Lines.Onward(line, piece, into, 0);
        (_north, _east) = ((lat - onLat) * 60, Sphere.WrapLongitude(lon - onLon) * 60 * Math.Cos(double.DegreesToRadians(lat)));
        _aside = Math.Sqrt(_north * _north + _east * _east);
    }

    /// <summary>How many flights took this way.</summary>
    public int Flights { get; }
    public double RemainingNm { get; }
    /// <summary>From airport to airport.</summary>
    public double LengthNm { get; }

    /// <summary>Where it is when it has gone on for a while, and which way it is flying there.</summary>
    public (double Lat, double Lon, double Course) After(double distanceNm)
    {
        var (lat, lon, course) = Lines.Onward(_line, _piece, _into, distanceNm);
        if (_aside < 0.1) return (lat, lon, course);
        // Everybody ends at the airport.
        var left = Math.Exp(-distanceNm / EaseNm) * Math.Clamp((RemainingNm - distanceNm) / KnownWays.AirportNm, 0, 1);
        var narrow = Math.Max(0.05, Math.Cos(double.DegreesToRadians(lat)));
        return (lat + _north * left / 60, Sphere.WrapLongitude(lon + _east * left / 60 / narrow), course);
    }

    /// <summary>The line to draw: from where it is to the end, as <c>[lon, lat]</c>.</summary>
    public IReadOnlyList<double[]> Draw()
    {
        List<double> at = [.. Easing.Where(distance => _aside > 0.5 && distance < RemainingNm)];
        var (passed, piece) = (-_into, Math.Max(LongestPieceNm, RemainingNm / (MostPoints / 2)));
        for (var i = _piece; i < _line.Length - 1; i++)
        {
            var length = Lines.Distance(_line[i], _line[i + 1]);
            var parts = (int)Math.Ceiling(length / piece);
            for (var part = 1; part <= parts; part++)
            {
                if (passed + length * part / parts is var distance && distance > 1 && distance < RemainingNm - 0.01) at.Add(distance);
            }
            passed += length;
        }
        at.Sort();
        var end = _line[^1];
        List<Spot> line = [new((float)_lat, (float)_lon), .. at.Select(After).Select(place => new Spot((float)place.Lat, (float)place.Lon)), end];
        var drawn = line.Count <= MostPoints ? line : [.. Lines.Simplify([.. line], 0.5, MostPoints)];
        return [.. drawn.Select(spot => new[] { Math.Round(spot.Lon, 4), Math.Round(spot.Lat, 4) })];
    }
}
