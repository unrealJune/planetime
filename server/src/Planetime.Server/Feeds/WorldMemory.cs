using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>
/// What survives a restart: how busy each place was, and who was flying where. It says nothing about what anybody looked
/// at. Our own service isn't in it, because it has the same and more in memory.
/// </summary>
public sealed class WorldMemory(ServerOptions server, IEnumerable<Feed> feeds, Borders borders, ILogger<WorldMemory> logger)
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly List<Feed> _feeds = [.. feeds];
    private readonly string _path = Path.Combine(server.DataDir, "world.json.gz");

    public static string NameOf(Circle place) => FormattableString.Invariant($"{place.Lat} {place.Lon}");

    public void Save(IReadOnlyDictionary<string, int> places, IEnumerable<Report> reports)
    {
        var aircraft = reports.Where(report => !_feeds[report.Source].Unhurried && IsTheirs(report.Aircraft, report.Source))
            .Select(report => new Saved(
                report.Aircraft, report.At, _feeds[report.Source].Name, PackedTrail.Pack(report.Trail ?? []), report.PastAsked, report.Away));
        try
        {
            Directory.CreateDirectory(server.DataDir);
            var fresh = _path + ".new";
            using (var file = new GZipStream(File.Create(fresh), CompressionLevel.Fastest)) JsonSerializer.Serialize(file, new Known(places, aircraft), Json);
            File.Move(fresh, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The world could not be saved: {Reason}", error.GetType().Name);
        }
    }

    public (IReadOnlyDictionary<string, int> Places, List<Report> Reports) Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using var file = new GZipStream(File.OpenRead(_path), CompressionMode.Decompress);
                if (JsonSerializer.Deserialize<Known>(file, Json) is { Places: { } places, Aircraft: { } aircraft })
                {
                    // The sources may be others by now, and a place may belong to somebody else.
                    var reports = aircraft.Select(saved => new Report(
                            saved.Aircraft, saved.At, _feeds.FindIndex(feed => feed.Name == saved.Source), saved.Trail is { } trail ? PackedTrail.Unpack(trail) : null, saved.PastAsked, saved.Away))
                        .Where(report => report.Source >= 0 && IsTheirs(report.Aircraft, report.Source));
                    return (places, [.. reports]);
                }
            }
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("What was known of the world could not be read: {Reason}", error.GetType().Name);
        }
        return (new Dictionary<string, int>(), []);
    }

    private bool IsTheirs(Aircraft aircraft, int source) => borders.Of(aircraft.Lat, aircraft.Lon) == source;

    private sealed record Known(IReadOnlyDictionary<string, int> Places, IEnumerable<Saved> Aircraft);

    private sealed record Saved(Aircraft Aircraft, long At, string Source, byte[]? Trail = null, bool PastAsked = false, bool Away = false);
}
