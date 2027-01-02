using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>Where an aircraft was. In JSON: <c>[lon, lat, altitude, at]</c>.</summary>
[JsonConverter(typeof(TrailPointConverter))]
public readonly record struct TrailPoint(double Lon, double Lat, int? Altitude, long At);

/// <summary>One aircraft with its history, as of one moment.</summary>
/// <param name="Aircraft">As it was last reported.</param>
/// <param name="ReportedAt">When that was.</param>
/// <param name="Trail">Where it has been.</param>
/// <param name="Now">What can be shown of it now: the same, or an estimate. Null when it has landed or left.</param>
public sealed record Sighting(Aircraft Aircraft, long ReportedAt, IReadOnlyList<TrailPoint> Trail, Aircraft? Now);

/// <summary>An aircraft as a source last reported it. <c>Source</c> is its place in the list of sources.</summary>
public sealed record Report(Aircraft Aircraft, long At, int Source);

/// <summary>Everything seen lately: the newest state of each aircraft, and the path it flew while someone was looking.</summary>
public sealed class AircraftStore(TimeProvider clock, Estimates estimates)
{
    /// <summary>Up to 20,000 fly at once, and those who have landed since are the first to go.</summary>
    private const int MaxAircraft = 25_000;
    private const int MaxTrail = 500;
    private const double MovedNm = 0.05;
    private const double FastestKnots = 1800;
    private static readonly long BreakInTrail = (long)TimeSpan.FromHours(1).TotalMilliseconds;
    /// <summary>After a silence this long even its trail would start over, so there is nothing left to keep.</summary>
    private static readonly long Forget = BreakInTrail;

    /// <summary>For this long a report is as good as new. The apps glide each aircraft on from it.</summary>
    private const long Fresh = 60_000;
    /// <summary>How long somebody too slow to be guessed stays where they were.</summary>
    private const long Lingers = 600_000;
    /// <summary>How far a guess may be off after each minute.</summary>
    private const double DriftNm = 3;
    private static readonly long StraightFor = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _known = [];
    private long _prunedAt;

    public int Count { get { lock (_gate) return _known.Count; } }

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <param name="seen">What a source said.</param>
    /// <param name="reportedAt">When.</param>
    /// <param name="source">Its place in the list of sources.</param>
    public void Apply(IEnumerable<Aircraft> seen, long reportedAt, int source = 0)
    {
        lock (_gate)
        {
            foreach (var aircraft in seen)
            {
                if (!_known.TryGetValue(aircraft.Hex, out var entry))
                {
                    _known[aircraft.Hex] = new Entry(aircraft, reportedAt, source);
                    continue;
                }
                entry.Update(aircraft, reportedAt, source);
            }
            if (reportedAt - _prunedAt > 60_000) Prune();
        }
    }

    /// <summary>
    /// Takes note of who should have been in a circle that was just asked about, and wasn't: they have landed or left.
    /// Nobody is shown after that until they are reported again.
    /// </summary>
    /// <param name="circle">What was asked for.</param>
    /// <param name="answeredAt">When. Whoever was in the answer has been applied with the same time.</param>
    /// <param name="speaksFor">Whether the answer counts at a place.</param>
    public void Miss(Circle circle, long answeredAt, Func<double, double, bool> speaksFor)
    {
        lock (_gate)
        {
            foreach (var entry in _known.Values)
            {
                if (entry.Missed || entry.ReportedAt >= answeredAt) continue;
                var last = entry.Latest;
                var minutes = Math.Max(0, answeredAt - last.PositionAt) / 60_000.0;
                var reach = circle.RadiusNm + minutes * Estimates.FastestKnots / 60;
                if (Math.Abs(last.Lat - circle.Lat) * 60 > reach || Sphere.Distance(last.Lat, last.Lon, circle.Lat, circle.Lon) > reach) continue;

                // Near the edge it may just have flown out. The longer the silence, the less is known about where.
                var (lat, lon) = entry.Guess(estimates, answeredAt) is { } guess ? (guess.Lat, guess.Lon) : (last.Lat, last.Lon);
                var margin = Math.Clamp(minutes * DriftNm, 1, Tiles.MarginNm);
                if (Sphere.Distance(lat, lon, circle.Lat, circle.Lon) <= circle.RadiusNm - margin && speaksFor(lat, lon)) entry.Missed = true;
            }
        }
    }

    /// <summary>It isn't where it should be, and nobody may say where it is.</summary>
    public void Lose(string hex)
    {
        lock (_gate)
        {
            if (_known.TryGetValue(hex, out var entry)) entry.Missed = true;
        }
    }

    /// <summary>What was known before a restart. Whatever has been reported since then is better.</summary>
    public void Restore(IEnumerable<Report> reports)
    {
        lock (_gate)
        {
            foreach (var (aircraft, at, source) in reports) _known.TryAdd(aircraft.Hex, new Entry(aircraft, at, source));
        }
    }

    /// <summary>Everybody who can still be shown or guessed.</summary>
    public List<Report> Recent()
    {
        var now = Now;
        lock (_gate)
        {
            return [.. _known.Values.Where(e => !e.Missed && Estimates.CanGuess(e.Latest, now)).Select(e => new Report(e.Latest, e.ReportedAt, e.Source))];
        }
    }

    /// <summary>Gives an aircraft a past. Used by the simulated sky.</summary>
    public void Seed(Aircraft latest, IEnumerable<TrailPoint> past, long reportedAt)
    {
        lock (_gate)
        {
            var entry = _known[latest.Hex] = new Entry(latest, reportedAt, source: 0);
            entry.Trail.Clear();
            foreach (var point in past) entry.Extend(point);
        }
    }

    /// <summary>Who is in a viewport now: as reported where that is recent, and where they should be by now where it is not.</summary>
    public List<Aircraft> In(Bbox view)
    {
        var now = Now;
        var near = view.Grow(Estimates.FurthestNm);
        List<Aircraft> there = [];
        lock (_gate)
        {
            foreach (var entry in _known.Values)
            {
                if (!near.Contains(entry.Latest.Lat, entry.Latest.Lon)) continue;
                if (entry.Show(estimates, now) is { } aircraft && view.Contains(aircraft.Lat, aircraft.Lon)) there.Add(aircraft);
            }
        }
        return there;
    }

    public Sighting? Find(string hex)
    {
        lock (_gate)
        {
            return _known.TryGetValue(hex, out var entry) ? new Sighting(entry.Latest, entry.ReportedAt, [.. entry.Trail], entry.Show(estimates, Now)) : null;
        }
    }

    public List<Aircraft> Where(Func<Aircraft, bool> match, long reportedSince)
    {
        var now = Now;
        lock (_gate)
        {
            return [.. _known.Values.Where(e => e.ReportedAt >= reportedSince && match(e.Latest)).Select(e => e.Show(estimates, now) ?? e.Latest)];
        }
    }

    private void Prune()
    {
        _prunedAt = Now;
        foreach (var (hex, entry) in _known)
        {
            if (_prunedAt - entry.ReportedAt > Forget) _known.Remove(hex);
        }
        if (_known.Count <= MaxAircraft) return;
        foreach (var hex in _known.OrderBy(pair => pair.Value.ReportedAt).Take(_known.Count - MaxAircraft).Select(pair => pair.Key).ToList())
        {
            _known.Remove(hex);
        }
    }

    private sealed class Entry
    {
        private int _strays;
        private Way? _way;

        public Entry(Aircraft first, long reportedAt, int source)
        {
            (Latest, ReportedAt, Source) = (first, reportedAt, source);
            Trail.Add(Point(first));
        }

        public Aircraft Latest { get; private set; }
        public long ReportedAt { get; private set; }
        public int Source { get; private set; }
        /// <summary>It was not where it should have been, and nobody has reported it since.</summary>
        public bool Missed { get; set; }
        public List<TrailPoint> Trail { get; } = [];

        public Aircraft? Show(Estimates estimates, long now)
        {
            if (Missed || Latest.IsParked) return null;
            var age = now - ReportedAt;
            if (age <= Fresh) return Latest;
            if (Guess(estimates, now) is { } guess) return guess;
            return Estimates.IsSlow(Latest) && !Latest.OnGround && age <= Lingers && estimates.Owns(Source, Latest) ? Latest : null;
        }

        public Aircraft? Guess(Estimates estimates, long now)
        {
            if (!Estimates.CanGuess(Latest, now)) return null;
            _way ??= estimates.WayOf(Latest);
            return estimates.At(Latest, Source, _way ?? Way.Unknown, now);
        }

        public void Update(Aircraft aircraft, long reportedAt, int source)
        {
            if (reportedAt >= ReportedAt) (ReportedAt, Source, Missed) = (reportedAt, source, false);
            if (aircraft.PositionAt < Latest.PositionAt) return;

            // A callsign arrives in its own message, so it can be missing for a while; a different one is a new flight.
            var newFlight = aircraft.Callsign is not null && Latest.Callsign is not null && aircraft.Callsign != Latest.Callsign;
            var silence = aircraft.PositionAt - Latest.PositionAt;
            if (newFlight || silence > BreakInTrail) Trail.Clear();
            _way = null;
            Latest = aircraft with
            {
                Callsign = aircraft.Callsign ?? Latest.Callsign,
                Registration = aircraft.Registration ?? Latest.Registration,
                TypeCode = aircraft.TypeCode ?? Latest.TypeCode,
                Shape = aircraft.TypeCode is null && Latest.TypeCode is not null ? Latest.Shape : aircraft.Shape,
            };
            Extend(Point(aircraft));
        }

        public void Extend(TrailPoint next)
        {
            if (Trail.Count == 0)
            {
                Trail.Add(next);
                return;
            }

            var last = Trail[^1];
            if (next.At <= last.At) return;
            var moved = Sphere.Distance(last.Lat, last.Lon, next.Lat, next.Lon);
            if (moved < MovedNm) return;

            if (moved > 5 && moved / ((next.At - last.At) / 3_600_000.0) > FastestKnots)
            {
                // One impossible jump is a bad position. Three in a row mean the aircraft really is elsewhere.
                if (++_strays < 3) return;
                Trail.Clear();
            }
            _strays = 0;

            if (Trail.Count >= 2 && IsOnTheWay(Trail[^2], last, next)) Trail[^1] = next;
            else Trail.Add(next);

            if (Trail.Count > MaxTrail) ThinOlderHalf();
        }

        /// <summary>Whether the middle point adds nothing: same direction, same climb, and not long ago.</summary>
        private static bool IsOnTheWay(TrailPoint a, TrailPoint b, TrailPoint c)
        {
            if (c.At - a.At > StraightFor || a.Altitude is null != b.Altitude is null || b.Altitude is null != c.Altitude is null) return false;
            if (Sphere.Turn(Sphere.Bearing(a.Lat, a.Lon, b.Lat, b.Lon), Sphere.Bearing(b.Lat, b.Lon, c.Lat, c.Lon)) > 1.5) return false;
            if (a.Altitude is not { } from || b.Altitude is not { } middle || c.Altitude is not { } to) return true;
            return Math.Abs(from + (to - from) * ((double)(b.At - a.At) / (c.At - a.At)) - middle) < 100;
        }

        private void ThinOlderHalf()
        {
            var index = 0;
            var half = Trail.Count / 2;
            Trail.RemoveAll(_ => index++ is var i && i > 0 && i < half && i % 2 == 1);
        }

        private static TrailPoint Point(Aircraft aircraft) => new(aircraft.Lon, aircraft.Lat, aircraft.Altitude, aircraft.PositionAt);
    }
}

public sealed class TrailPointConverter : JsonConverter<TrailPoint>
{
    public override TrailPoint Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();

    public override void Write(Utf8JsonWriter writer, TrailPoint value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.Lon);
        writer.WriteNumberValue(value.Lat);
        if (value.Altitude is { } altitude) writer.WriteNumberValue(altitude);
        else writer.WriteNullValue();
        writer.WriteNumberValue(value.At);
        writer.WriteEndArray();
    }
}
