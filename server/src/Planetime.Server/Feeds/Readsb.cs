using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Reference;

namespace Planetime.Server.Feeds;

/// <summary>An aircraft as the API returns it. See docs/API.md.</summary>
public sealed record Aircraft
{
    public required string Hex { get; init; }
    public string? Callsign { get; init; }
    public string? Registration { get; init; }
    public string? TypeCode { get; init; }
    public required string Shape { get; init; }
    public string? Outline { get; init; }
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public double? Track { get; init; }
    public int? Altitude { get; init; }
    public bool OnGround { get; init; }
    public int? Speed { get; init; }
    public int? VerticalRate { get; init; }
    public required long PositionAt { get; init; }

    /// <summary>When it was last reported, if this is where it should be by now and not where it was seen.</summary>
    public long? EstimatedSince { get; init; }
    public string? Emergency { get; init; }
    public bool Military { get; init; }

    [JsonIgnore] public bool IsParked => OnGround && Speed is null or 0;
}

/// <summary>Reads the JSON that readsb writes and adsb.fi and others pass on.</summary>
public static class Readsb
{
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    public static async Task<List<Aircraft>> ReadAsync(Stream body, AircraftTypes types, long receivedAt, CancellationToken cancel)
    {
        var answer = await JsonSerializer.DeserializeAsync<Answer>(body, Json, cancel) ?? throw new JsonException("The answer is empty.");
        var entries = answer.Ac ?? answer.Aircraft ?? throw new JsonException("The answer has no aircraft list.");
        // readsb itself counts in seconds, those who pass it on in milliseconds. A clock ahead of ours would put positions in the future.
        var now = answer.Now switch { null => receivedAt, < 1e11 => (long)(answer.Now.Value * 1000), _ => (long)answer.Now.Value };
        now = Math.Min(now, receivedAt);
        return [.. entries.Select(entry => Read(entry, types, now)).OfType<Aircraft>()];
    }

    private static Aircraft? Read(Entry entry, AircraftTypes types, long now)
    {
        if (entry.Hex is not { Length: > 0 and <= 12 } || entry.Lat is not { } lat || entry.Lon is not { } lon) return null;
        if (lat is < -90 or > 90 || lon is < -180 or > 180) return null;

        var onGround = entry.AltBaro.ValueKind == JsonValueKind.String && entry.AltBaro.GetString() == "ground";
        var altitude = entry.AltBaro.ValueKind == JsonValueKind.Number ? entry.AltBaro.GetDouble() : entry.AltGeom;
        var type = Text(entry.Type);
        var known = types.Find(type);
        var shape = Shapes.Of(entry.Category, known);
        return new Aircraft
        {
            Hex = entry.Hex.ToLowerInvariant(),
            Callsign = Text(entry.Flight),
            Registration = Text(entry.Registration),
            TypeCode = type,
            Shape = shape,
            Outline = Shapes.OutlineOf(shape, known),
            Lat = Math.Round(lat, 5),
            Lon = Math.Round(lon, 5),
            Track = (entry.Track ?? entry.TrueHeading) is { } track ? Math.Round(track, 1) : null,
            Altitude = onGround ? null : Whole(altitude),
            OnGround = onGround,
            Speed = Whole(entry.GroundSpeed),
            VerticalRate = onGround ? null : Whole(entry.BaroRate ?? entry.GeomRate),
            PositionAt = now - (long)(Math.Max(0, entry.SeenPos ?? 0) * 1000),
            Emergency = Emergency(entry),
            Military = (entry.DbFlags & 1) != 0,
        };
    }

    private static string? Text(string? value) => value?.Trim() is { Length: > 0 } text ? text.ToUpperInvariant() : null;

    private static int? Whole(double? value) => value is { } number && double.IsFinite(number) ? (int)Math.Round(number) : null;

    private static string? Emergency(Entry entry) => entry.Emergency is { Length: > 0 } and not "none" ? entry.Emergency : entry.Squawk switch
    {
        "7500" => "unlawful",
        "7600" => "nordo",
        "7700" => "general",
        _ => null,
    };

    private sealed record Answer
    {
        [JsonPropertyName("ac")] public List<Entry>? Ac { get; init; }
        [JsonPropertyName("aircraft")] public List<Entry>? Aircraft { get; init; }
        [JsonPropertyName("now")] public double? Now { get; init; }
    }

    private sealed record Entry
    {
        [JsonPropertyName("hex")] public string? Hex { get; init; }
        [JsonPropertyName("flight")] public string? Flight { get; init; }
        [JsonPropertyName("r")] public string? Registration { get; init; }
        [JsonPropertyName("t")] public string? Type { get; init; }
        [JsonPropertyName("category")] public string? Category { get; init; }
        /// <summary>Feet, or the word "ground".</summary>
        [JsonPropertyName("alt_baro")] public JsonElement AltBaro { get; init; }
        [JsonPropertyName("alt_geom")] public double? AltGeom { get; init; }
        [JsonPropertyName("gs")] public double? GroundSpeed { get; init; }
        [JsonPropertyName("track")] public double? Track { get; init; }
        [JsonPropertyName("true_heading")] public double? TrueHeading { get; init; }
        [JsonPropertyName("baro_rate")] public double? BaroRate { get; init; }
        [JsonPropertyName("geom_rate")] public double? GeomRate { get; init; }
        [JsonPropertyName("lat")] public double? Lat { get; init; }
        [JsonPropertyName("lon")] public double? Lon { get; init; }
        /// <summary>Seconds since the position was received.</summary>
        [JsonPropertyName("seen_pos")] public double? SeenPos { get; init; }
        [JsonPropertyName("squawk")] public string? Squawk { get; init; }
        [JsonPropertyName("emergency")] public string? Emergency { get; init; }
        /// <summary>Bit 0 is set for military aircraft.</summary>
        [JsonPropertyName("dbFlags")] public int DbFlags { get; init; }
    }
}
