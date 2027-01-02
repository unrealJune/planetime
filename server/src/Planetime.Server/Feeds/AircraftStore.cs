using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>
/// Where an aircraft was. In JSON: <c>[lon, lat, altitude, at]</c>. There are hundreds of thousands of these, so each is 16
/// bytes: millionths of a degree, which is what sources send, and the altitude and the time in one number.
/// </summary>
[JsonConverter(typeof(TrailPointConverter))]
public readonly record struct TrailPoint
{
    private const int AltitudeBits = 18, NoAltitude = -(1 << (AltitudeBits - 1));
    private readonly int _lon, _lat;
    private readonly long _atAndAltitude;

    public TrailPoint(double lon, double lat, int? altitude, long at)
    {
        (_lon, _lat) = ((int)Math.Round(lon * 1e6), (int)Math.Round(lat * 1e6));
        var feet = altitude is { } known ? Math.Clamp(known, NoAltitude + 1, -NoAltitude - 1) : NoAltitude;
        _atAndAltitude = at << AltitudeBits | (uint)feet & ((1u << AltitudeBits) - 1);
    }

    public double Lon => _lon / 1e6;
    public double Lat => _lat / 1e6;
    public int? Altitude => (int)(_atAndAltitude << (64 - AltitudeBits) >> (64 - AltitudeBits)) is var feet && feet != NoAltitude ? feet : null;
    /// <summary>Unix milliseconds.</summary>
    public long At => _atAndAltitude >> AltitudeBits;
}

/// <summary>One aircraft with its history, as of one moment.</summary>
/// <param name="Aircraft">As it was last reported.</param>
/// <param name="ReportedAt">When that was.</param>
/// <param name="Trail">Where it has been.</param>
/// <param name="Now">What can be shown of it now: the same, or an estimate. Null when it has landed or left.</param>
/// <param name="PastAsked">Whether somebody has been asked already where this flight was before it was seen here.</param>
public sealed record Sighting(Aircraft Aircraft, long ReportedAt, IReadOnlyList<TrailPoint> Trail, Aircraft? Now, bool PastAsked = false);

/// <summary>An aircraft as a source last reported it, and the way it had come.</summary>
/// <param name="Aircraft">As it was reported.</param>
/// <param name="At">When.</param>
/// <param name="Source">Its place in the list of sources.</param>
/// <param name="Trail">Where it has been.</param>
/// <param name="PastAsked">See <see cref="Sighting"/>.</param>
/// <param name="Away">Nobody hears it, so it must not be shown. It may turn up again at the other side of an ocean.</param>
public sealed record Report(Aircraft Aircraft, long At, int Source, TrailPoint[]? Trail = null, bool PastAsked = false, bool Away = false);

/// <summary>Everything seen lately: the newest state of each aircraft, and the path it flew while someone was looking.</summary>
public sealed class AircraftStore(TimeProvider clock, Estimates estimates)
{
    /// <summary>Up to 20,000 fly at once, and those who have landed since are the first to go.</summary>
    private const int MaxAircraft = 25_000;
    private const int MaxTrail = 500;
    private const double MovedNm = 0.05;
    private const double FastestKnots = 1800;
    /// <summary>After a silence this long an aircraft is no longer among those to go through for every map.</summary>
    private static readonly long Forget = (long)TimeSpan.FromHours(1).TotalMilliseconds;
    /// <summary>Those who were cruising then are kept aside for as long as it takes to cross any ocean.</summary>
    private static readonly long LongestCrossing = (long)TimeSpan.FromHours(12).TotalMilliseconds;
    private const int MostAway = 10_000;
    private const int CruisingFt = 10_000;

    /// <summary>For this long a report is as good as new. The apps glide each aircraft on from it.</summary>
    private const long Fresh = 60_000;
    /// <summary>How long somebody too slow to be guessed stays where they were.</summary>
    private const long Lingers = 600_000;
    /// <summary>How far a guess may be off after each minute.</summary>
    private const double DriftNm = 3;
    private static readonly long StraightFor = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;
    /// <summary>Points of ours that are further apart have room for somebody else's between them.</summary>
    private static readonly long Hole = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _known = [];
    private readonly Dictionary<string, Entry> _away = [];
    /// <summary>Flights that are over and that nobody has taken yet.</summary>
    private readonly List<(string Callsign, TrailPoint[] Trail)> _finished = [];
    private const int MostFinished = 5_000;
    /// <summary>Whoever was low and has been silent for this long has landed.</summary>
    private static readonly long Landed = (long)TimeSpan.FromMinutes(15).TotalMilliseconds;
    private long _prunedAt;

    /// <summary>Whether somebody comes for the flights that are over.</summary>
    public bool KeepFinished { get; set; }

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
                    if (!_away.Remove(aircraft.Hex, out entry))
                    {
                        _known[aircraft.Hex] = new Entry(aircraft, reportedAt, source);
                        continue;
                    }
                    _known[aircraft.Hex] = entry;
                }
                if (entry.IsOver(aircraft)) Finish(entry);
                entry.Update(aircraft, reportedAt, source);
            }
            if (reportedAt - _prunedAt > 60_000) Prune();
        }
    }

    /// <summary>
    /// The flights that are over since the last time, with where they were seen. None that somebody else has told us about:
    /// what OpenSky knows is not ours to keep.
    /// </summary>
    public List<(string Callsign, TrailPoint[] Trail)> TakeFinished()
    {
        var now = Now;
        lock (_gate)
        {
            foreach (var entry in _known.Values)
            {
                if (entry.Latest.OnGround || (now - entry.ReportedAt > Landed && entry.Latest.Altitude is null or < CruisingFt)) Finish(entry);
            }
            List<(string, TrailPoint[])> finished = [.. _finished];
            _finished.Clear();
            return finished;
        }
    }

    private void Finish(Entry entry)
    {
        if (!KeepFinished || entry.Taken) return;
        entry.Taken = true;
        if (entry is { PastAsked: false, Latest: { Callsign: { } callsign, Military: false }, Trail.Count: > 2 } && _finished.Count < MostFinished) _finished.Add((callsign, [.. entry.Trail]));
    }

    /// <summary>Where a callsign was seen before a moment. Empty when OpenSky had a part in that.</summary>
    public IReadOnlyList<TrailPoint> Before(string callsign, long at, long within)
    {
        lock (_gate)
        {
            var entry = _known.Values.Concat(_away.Values).FirstOrDefault(each => each.Latest.Callsign == callsign);
            return entry is null or { PastAsked: true } ? [] : entry.Trail.FindAll(point => point.At < at && at - point.At < within);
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
            foreach (var report in reports) (report.Away ? _away : _known).TryAdd(report.Aircraft.Hex, new Entry(report));
        }
    }

    /// <summary>Everybody who can still be shown or guessed, and those who may turn up again.</summary>
    public List<Report> Recent()
    {
        var now = Now;
        lock (_gate)
        {
            List<Report> recent = new(_known.Count + _away.Count);
            foreach (var entry in _known.Values.Concat(_away.Values))
            {
                var away = entry.Missed || !Estimates.CanGuess(entry.Latest, now);
                if (!away || MayTurnUp(entry, now)) recent.Add(new Report(entry.Latest, entry.ReportedAt, entry.Source, [.. entry.Trail], entry.PastAsked, away));
            }
            return recent;
        }
    }

    /// <summary>
    /// Adds what somebody else saw of a flight before it was seen here, and while nobody was looking. An empty past says that
    /// there is nothing to be had. Either way nobody has to be asked about this flight again.
    /// </summary>
    public void Complete(string hex, string? callsign, IReadOnlyList<TrailPoint> past)
    {
        lock (_gate)
        {
            if (_known.TryGetValue(hex, out var entry) && entry.Latest.Callsign == callsign) entry.Complete(past);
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
            return _known.TryGetValue(hex, out var entry) ? new Sighting(entry.Latest, entry.ReportedAt, [.. entry.Trail], entry.Show(estimates, Now), entry.PastAsked) : null;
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
            if (_prunedAt - entry.ReportedAt <= Forget) continue;
            _known.Remove(hex);
            if (!MayTurnUp(entry, _prunedAt)) continue;
            entry.Trail.TrimExcess();
            _away[hex] = entry;
        }
        foreach (var (hex, entry) in _away)
        {
            if (MayTurnUp(entry, _prunedAt)) continue;
            _away.Remove(hex);
            // It landed where nobody hears it, which can be near enough.
            Finish(entry);
        }
        DropOldest(_known, MaxAircraft);
        DropOldest(_away, MostAway);
    }

    private static void DropOldest(Dictionary<string, Entry> from, int most)
    {
        if (from.Count <= most) return;
        foreach (var hex in from.OrderBy(pair => pair.Value.ReportedAt).Take(from.Count - most).Select(pair => pair.Key).ToList()) from.Remove(hex);
    }

    /// <summary>Whether it was cruising when it was last heard. Whoever was lower has landed by now.</summary>
    private static bool MayTurnUp(Entry entry, long now) =>
        now - entry.ReportedAt <= LongestCrossing && entry.Latest is { OnGround: false, Callsign: not null, Altitude: >= CruisingFt };

    private sealed class Entry
    {
        private int _strays;
        private Way? _way;

        public Entry(Aircraft first, long reportedAt, int source)
        {
            (Latest, ReportedAt, Source) = (first, reportedAt, source);
            Trail.Add(Point(first));
        }

        public Entry(Report report)
        {
            (Latest, ReportedAt, Source, PastAsked) = (report.Aircraft, report.At, report.Source, report.PastAsked);
            if (report.Trail is { Length: > 0 } trail) Trail.AddRange(trail);
            else Trail.Add(Point(report.Aircraft));
        }

        public Aircraft Latest { get; private set; }
        public long ReportedAt { get; private set; }
        public int Source { get; private set; }
        /// <summary>It was not where it should have been, and nobody has reported it since.</summary>
        public bool Missed { get; set; }
        public List<TrailPoint> Trail { get; } = [];
        /// <summary>For this flight. The next one has a past of its own.</summary>
        public bool PastAsked { get; private set; }
        /// <summary>Whoever wants flights that are over has this one already.</summary>
        public bool Taken { get; set; }

        /// <summary>Whether this begins another flight.</summary>
        public bool IsOver(Aircraft next) => next.PositionAt >= Latest.PositionAt && (IsAnother(next) || !IsSameFlight(Latest, next));

        /// <summary>A callsign arrives in its own message, so it can be missing for a while; a different one is a new flight.</summary>
        private bool IsAnother(Aircraft next) => next.Callsign is not null && Latest.Callsign is not null && next.Callsign != Latest.Callsign;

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

            if (IsOver(aircraft)) StartOver();
            // It wasn't over, or this is the next leg under the same callsign.
            else if (!aircraft.OnGround) Taken = false;
            _way = null;
            Latest = aircraft with
            {
                Callsign = aircraft.Callsign ?? Latest.Callsign,
                Registration = aircraft.Registration ?? Latest.Registration,
                TypeCode = aircraft.TypeCode ?? Latest.TypeCode,
                Shape = aircraft.TypeCode is null && Latest.TypeCode is not null ? Latest.Shape : aircraft.Shape,
                Outline = aircraft.TypeCode is null && Latest.TypeCode is not null ? Latest.Outline : aircraft.Outline,
            };
            Extend(Point(aircraft));
        }

        /// <summary>
        /// After a long silence the callsign alone doesn't tell: the next leg can have the same. But whoever has been on the
        /// ground meanwhile has not come as far as they would have in the air.
        /// </summary>
        private static bool IsSameFlight(Aircraft before, Aircraft now)
        {
            var silence = now.PositionAt - before.PositionAt;
            if (silence <= Forget) return true;
            if (silence > LongestCrossing || before.OnGround || before.Altitude is null or < CruisingFt) return false;
            return Sphere.Distance(before.Lat, before.Lon, now.Lat, now.Lon) / (silence / 3_600_000.0) > (before.Speed ?? now.Speed ?? 400) * 0.6;
        }

        private void StartOver()
        {
            Trail.Clear();
            (PastAsked, Taken) = (false, false);
        }

        public void Complete(IReadOnlyList<TrailPoint> past)
        {
            PastAsked = true;
            if (past.Count == 0) return;
            List<TrailPoint> whole = new(Trail.Count + past.Count);
            var next = 0;
            foreach (var mine in Trail)
            {
                // Up to the first of ours, and then only where there is a hole.
                var hole = whole.Count == 0 || mine.At - whole[^1].At > Hole;
                for (; next < past.Count && past[next].At < mine.At; next++)
                {
                    if (hole && (whole.Count == 0 || past[next].At > whole[^1].At)) whole.Add(past[next]);
                }
                if (whole.Count > 0 && !IsPossible(whole[^1], mine)) return;
                whole.Add(mine);
            }
            Trail.Clear();
            Trail.AddRange(whole);
            while (Trail.Count > MaxTrail) ThinOlderHalf();
        }

        private static bool IsPossible(TrailPoint from, TrailPoint to)
        {
            var moved = Sphere.Distance(from.Lat, from.Lon, to.Lat, to.Lon);
            return moved <= 5 || moved / ((to.At - from.At) / 3_600_000.0) <= FastestKnots;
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

            if (!IsPossible(last, next))
            {
                // One impossible jump is a bad position. Three in a row mean the aircraft really is elsewhere.
                if (++_strays < 3) return;
                StartOver();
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
