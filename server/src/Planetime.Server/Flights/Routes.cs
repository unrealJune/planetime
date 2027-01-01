using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Reference;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Flights;

/// <summary>The <c>Routes</c> section.</summary>
public sealed record RoutesOptions
{
    /// <summary>With <c>{prefix}</c> and <c>{callsign}</c>. Empty turns free routes off.</summary>
    public string UrlTemplate { get; init; } = "https://vrs-standing-data.adsb.lol/routes/{prefix}/{callsign}.json";
}

/// <summary>Callsign → the airports it calls at, in order. Static files without a daily limit, so a day's cache is only politeness.</summary>
public sealed class Routes(RoutesOptions options, IHttpClientFactory clients, Airports airports, TimeProvider clock, ILogger<Routes> logger)
{
    public const string ClientName = "routes";
    private static readonly TimeSpan Keep = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryAfterFault = TimeSpan.FromMinutes(5);
    private const int MaxCached = 20_000;

    private readonly ConcurrentDictionary<string, Cached> _cache = new();

    public async Task<IReadOnlyList<Airport>?> FindAsync(string callsign, CancellationToken cancel)
    {
        if (options.UrlTemplate == "" || !callsign.All(char.IsAsciiLetterOrDigit) || callsign.Length < 4) return null;

        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(callsign, out var old) && old.Until <= now) _cache.TryRemove(callsign, out _);
        if (_cache.Count > MaxCached) _cache.Clear();
        Measures.Cache("routes", hit: _cache.ContainsKey(callsign));
        var cached = _cache.GetOrAdd(callsign, key => new Cached(now + Keep, new Lazy<Task<IReadOnlyList<Airport>?>>(() => FetchAsync(key))));
        return await cached.Route.Value.WaitAsync(cancel);
    }

    private async Task<IReadOnlyList<Airport>?> FetchAsync(string callsign)
    {
        try
        {
            var url = options.UrlTemplate.Replace("{prefix}", callsign[..2]).Replace("{callsign}", callsign);
            using var response = await clients.CreateClient(ClientName).GetAsync(url, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var route = await response.Content.ReadFromJsonAsync<Route>(CancellationToken.None);
            var stops = (route?.Airports ?? []).Select(Known).OfType<Airport>().ToList();
            return stops.Count >= 2 && stops.Count == route!.Airports!.Count ? stops : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("A route could not be read: {Reason}", error.GetType().Name);
            if (_cache.TryGetValue(callsign, out var cached)) _cache[callsign] = cached with { Until = clock.GetUtcNow() + RetryAfterFault };
            return null;
        }
    }

    /// <summary>Our own airport where there is one, so that names and elevations match the rest of the app.</summary>
    private Airport? Known(Stop stop) => airports.Find(stop.Icao) ?? (stop is { Icao: { } icao, Name: { } name, Lat: { } lat, Lon: { } lon }
        ? new Airport(icao, stop.Iata is { Length: 3 } iata ? iata : null, name, stop.Location, stop.Country, lat, lon, (int?)stop.Elevation)
        : null);

    private sealed record Cached(DateTimeOffset Until, Lazy<Task<IReadOnlyList<Airport>?>> Route);

    private sealed record Route([property: JsonPropertyName("_airports")] List<Stop>? Airports);

    private sealed record Stop(
        [property: JsonPropertyName("icao")] string? Icao,
        [property: JsonPropertyName("iata")] string? Iata,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("location")] string? Location,
        [property: JsonPropertyName("countryiso2")] string? Country,
        [property: JsonPropertyName("lat")] double? Lat,
        [property: JsonPropertyName("lon")] double? Lon,
        [property: JsonPropertyName("alt_feet")] double? Elevation);
}
