using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>Where an aircraft was. In JSON: <c>[lon, lat, altitude, at]</c>.</summary>
[JsonConverter(typeof(TrailPointConverter))]
public readonly record struct TrailPoint(double Lon, double Lat, int? Altitude, long At);

/// <summary>One aircraft with its history, as of one moment.</summary>
public sealed record Sighting(Aircraft Aircraft, long ReportedAt, IReadOnlyList<TrailPoint> Trail);

/// <summary>Everything seen lately: the newest state of each aircraft, and the path it flew while someone was looking.</summary>
public sealed class AircraftStore(TimeProvider clock)
{
    private const int MaxAircraft = 12_000;
    private const int MaxTrail = 500;
    private const double MovedNm = 0.05;
    private const double FastestKnots = 1800;
    private static readonly long Forget = (long)TimeSpan.FromHours(6).TotalMilliseconds;
    private static readonly long BreakInTrail = (long)TimeSpan.FromHours(1).TotalMilliseconds;
    private static readonly long StraightFor = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _known = [];
    private long _prunedAt;

    public int Count { get { lock (_gate) return _known.Count; } }

    public void Apply(IEnumerable<Aircraft> seen, long reportedAt)
    {
        lock (_gate)
        {
            foreach (var aircraft in seen)
            {
                if (!_known.TryGetValue(aircraft.Hex, out var entry))
                {
                    _known[aircraft.Hex] = new Entry(aircraft, reportedAt);
                    continue;
                }
                entry.Update(aircraft, reportedAt);
            }
            if (reportedAt - _prunedAt > 60_000) Prune();
        }
    }

    /// <summary>Gives an aircraft a past. Used by the simulated sky.</summary>
    public void Seed(Aircraft latest, IEnumerable<TrailPoint> past, long reportedAt)
    {
        lock (_gate)
        {
            var entry = _known[latest.Hex] = new Entry(latest, reportedAt);
            entry.Trail.Clear();
            foreach (var point in past) entry.Extend(point);
        }
    }

    /// <summary>The aircraft inside a viewport that pass <paramref name="current"/>, which is given each one and when it was last reported.</summary>
    public List<Aircraft> In(Bbox view, Func<Aircraft, long, bool> current)
    {
        lock (_gate)
        {
            return [.. _known.Values.Where(e => view.Contains(e.Latest.Lat, e.Latest.Lon) && current(e.Latest, e.ReportedAt)).Select(e => e.Latest)];
        }
    }

    public Sighting? Find(string hex)
    {
        lock (_gate)
        {
            return _known.TryGetValue(hex, out var entry) ? new Sighting(entry.Latest, entry.ReportedAt, [.. entry.Trail]) : null;
        }
    }

    public List<Aircraft> Where(Func<Aircraft, bool> match, long reportedSince)
    {
        lock (_gate)
        {
            return [.. _known.Values.Where(e => e.ReportedAt >= reportedSince && match(e.Latest)).Select(e => e.Latest)];
        }
    }

    private void Prune()
    {
        _prunedAt = clock.GetUtcNow().ToUnixTimeMilliseconds();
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

        public Entry(Aircraft first, long reportedAt)
        {
            (Latest, ReportedAt) = (first, reportedAt);
            Trail.Add(Point(first));
        }

        public Aircraft Latest { get; private set; }
        public long ReportedAt { get; private set; }
        public List<TrailPoint> Trail { get; } = [];

        public void Update(Aircraft aircraft, long reportedAt)
        {
            ReportedAt = Math.Max(ReportedAt, reportedAt);
            if (aircraft.PositionAt < Latest.PositionAt) return;

            // A callsign arrives in its own message, so it can be missing for a while; a different one is a new flight.
            var newFlight = aircraft.Callsign is not null && Latest.Callsign is not null && aircraft.Callsign != Latest.Callsign;
            var silence = aircraft.PositionAt - Latest.PositionAt;
            if (newFlight || silence > BreakInTrail) Trail.Clear();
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
