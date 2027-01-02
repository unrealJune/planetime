using System.IO.Compression;
using System.Text.Json;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Feeds.Replay;

/// <summary>
/// A recorded sky over Cincinnati that keeps moving, for building the app without spending the day's allowance.
/// tools/replay builds it. Each aircraft repeats a path of timed points, so its state at any moment is arithmetic.
/// </summary>
public sealed class ReplaySky
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IReadOnlyList<Actor> _actors;
    private readonly AircraftTypes _types;
    private readonly DateTimeOffset _startedAt;

    public ReplaySky(AircraftTypes types, TimeProvider clock)
    {
        (_types, _startedAt) = (types, clock.GetUtcNow());
        using var resource = typeof(ReplaySky).Assembly.GetManifestResourceStream("sky.json.gz") ?? throw new InvalidOperationException("The simulated sky is missing.");
        using var unzipped = new GZipStream(resource, CompressionMode.Decompress);
        _actors = JsonSerializer.Deserialize<Recording>(unzipped, Json)!.Aircraft;
    }

    public IEnumerable<Aircraft> At(DateTimeOffset now) => _actors.Select(actor => Show(actor, now)).OfType<Aircraft>();

    /// <summary>How often an aircraft has jumped back to the start of its path. One flying a closed loop never does.</summary>
    public IEnumerable<(string Hex, int Lap)> Laps(DateTimeOffset now) => _actors.Select(actor => (actor.Hex, actor.IsLoop ? 0 : (int)(Elapsed(actor, now) / actor.Period)));

    /// <summary>The path an aircraft has flown in this lap, including what came before it was first in range.</summary>
    public IEnumerable<TrailPoint> Past(string hex, DateTimeOffset now)
    {
        var actor = _actors.First(actor => actor.Hex == hex);
        var clock = Clock(actor, now);
        var points = actor.Points.Select(point => (point, at: point[3]!.Value)).Where(timed => timed.at < clock);
        if (actor.IsLoop)
        {
            points = actor.Points.Select(point => (point, at: point[3]!.Value - actor.Period)).SkipLast(1).Concat(points).Where(timed => timed.at > clock - 720);
        }
        var zero = now.ToUnixTimeMilliseconds() - clock * 1000;
        return points.Select(timed => new TrailPoint(timed.point[1]!.Value, timed.point[0]!.Value, (int?)timed.point[2], (long)(zero + timed.at * 1000)));
    }

    private double Elapsed(Actor actor, DateTimeOffset now) => (now - _startedAt).TotalSeconds + actor.Phase;
    private double Clock(Actor actor, DateTimeOffset now) => actor.Start + Elapsed(actor, now) % actor.Period;

    private Aircraft? Show(Actor actor, DateTimeOffset now)
    {
        // Real positions are a little old when they arrive, each by a different amount.
        var age = actor.Hex[^1] % 10 * 0.12;
        // On a closed loop, a second before the start is a second before the end. Anything else is not in range yet.
        var clock = Clock(actor, now) - age;
        if (actor.IsLoop && clock < actor.Start) clock += actor.Period;
        var next = actor.Points.FindIndex(point => point[3] > clock);
        if (next <= 0) return null;

        var (from, to) = (actor.Points[next - 1], actor.Points[next]);
        var seconds = to[3]!.Value - from[3]!.Value;
        var part = (clock - from[3]!.Value) / seconds;
        var (lat, lon) = (Between(from[0]!.Value, to[0]!.Value, part), Between(from[1]!.Value, to[1]!.Value, part));
        var onGround = from[2] is null;
        var type = _types.Find(actor.T);
        var shape = Shapes.Of(actor.Category, type);
        return new Aircraft
        {
            Hex = actor.Hex,
            Callsign = string.IsNullOrEmpty(actor.Flight) ? null : actor.Flight,
            Registration = actor.R,
            TypeCode = actor.T,
            Shape = shape,
            Outline = Shapes.OutlineOf(shape, type),
            Lat = Math.Round(lat, 5),
            Lon = Math.Round(lon, 5),
            Track = Math.Round(Heading(actor.Points, next, part), 1),
            Altitude = onGround ? null : (int)Math.Round(Between(from[2]!.Value, to[2] ?? from[2]!.Value, part) / 25) * 25,
            OnGround = onGround,
            Speed = (int)Math.Round(Sphere.Distance(from[0]!.Value, from[1]!.Value, to[0]!.Value, to[1]!.Value) / seconds * 3600),
            VerticalRate = onGround ? null : (int)Math.Round(((to[2] ?? from[2]!.Value) - from[2]!.Value) / seconds * 60 / 64) * 64,
            PositionAt = now.ToUnixTimeMilliseconds() - (long)(age * 1000),
        };
    }

    /// <summary>Turns smoothly from one segment's course into the next, as an aircraft does.</summary>
    private static double Heading(List<double?[]> points, int next, double part)
    {
        double Course(int index)
        {
            index = Math.Clamp(index, 1, points.Count - 1);
            return Sphere.Bearing(points[index - 1][0]!.Value, points[index - 1][1]!.Value, points[index][0]!.Value, points[index][1]!.Value);
        }

        var (here, other, weight) = part < 0.5 ? (Course(next), Course(next - 1), 0.5 - part) : (Course(next), Course(next + 1), part - 0.5);
        var turn = ((other - here) % 360 + 540) % 360 - 180;
        return (here + turn * weight + 360) % 360;
    }

    private static double Between(double from, double to, double part) => from + (to - from) * part;

    private sealed record Recording(List<Actor> Aircraft);

    /// <summary><c>Points</c> hold latitude, longitude, altitude (null on the ground) and seconds.</summary>
    private sealed record Actor(string Hex, string? Flight, string? R, string? T, string? Category, double Period, double Phase, double Start, List<double?[]> Points)
    {
        public bool IsLoop { get; } = Points[0][0] == Points[^1][0] && Points[0][1] == Points[^1][1];
    }
}
