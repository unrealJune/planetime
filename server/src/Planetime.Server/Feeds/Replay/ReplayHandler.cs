using System.Globalization;
using System.Net;
using System.Text.Json;
using Planetime.Server.Geo;

namespace Planetime.Server.Feeds.Replay;

/// <summary>Stands in for the network: answers the feed's requests from the simulated sky, in readsb's JSON.</summary>
public sealed class ReplayHandler(ReplaySky sky, ReplayMode mode, TimeProvider clock) : HttpMessageHandler
{
    private int _asked;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(Answer(request));

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        // The first answers are good, so that the app has an old sky to show in the states that follow.
        var first = Interlocked.Increment(ref _asked) == 1;
        if (mode == ReplayMode.Down && !first) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var now = clock.GetUtcNow();
        var part = request.RequestUri!.Segments.Select(segment => segment.Trim('/')).ToArray();
        var aircraft = part switch
        {
            [.., "lat", var lat, "lon", var lon, "dist", var radius] => Around(new Circle(Number(lat), Number(lon), (int)Number(radius)), now),
            [.., "point", var lat, var lon, var radius] => Around(new Circle(Number(lat), Number(lon), (int)Number(radius)), now),
            [.., var kind, var value] => sky.At(now).Where(a => string.Equals(kind switch { "hex" => a.Hex, "callsign" => a.Callsign, _ => a.Registration }, value, StringComparison.OrdinalIgnoreCase)),
            _ => [],
        };

        var (limit, remaining) = mode switch { ReplayMode.Slowed => (500, 190), ReplayMode.Exhausted => (500, first ? 24 : 0), _ => (7200, 6900) };
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { ac = aircraft.Select(a => Write(a, now)), now = now.ToUnixTimeMilliseconds() })),
        };
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit", $"{limit}, {limit};w=86400");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", remaining.ToString(CultureInfo.InvariantCulture));
        response.Headers.TryAddWithoutValidation("x-ratelimit-reset", "18000");
        return response;
    }

    private IEnumerable<Aircraft> Around(Circle circle, DateTimeOffset now) => sky.At(now).Where(aircraft => circle.Contains(aircraft.Lat, aircraft.Lon));

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static Dictionary<string, object?> Write(Aircraft a, DateTimeOffset now) => new()
    {
        ["hex"] = a.Hex,
        ["flight"] = a.Callsign?.PadRight(8),
        ["r"] = a.Registration,
        ["t"] = a.TypeCode,
        ["alt_baro"] = a.OnGround ? "ground" : a.Altitude,
        ["gs"] = a.Speed,
        ["track"] = a.Track,
        ["baro_rate"] = a.VerticalRate,
        ["lat"] = a.Lat,
        ["lon"] = a.Lon,
        ["seen_pos"] = (now.ToUnixTimeMilliseconds() - a.PositionAt) / 1000.0,
        ["category"] = a.Shape switch { "light" => "A1", "heavy" => "A5", "helicopter" => "A7", _ => "A3" },
    };
}

public enum ReplayMode { Off, Live, Slowed, Exhausted, Down }

public static class ReplayModes
{
    public static ReplayMode Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        null or "" or "0" or "false" or "off" => ReplayMode.Off,
        "1" or "true" or "live" => ReplayMode.Live,
        "slowed" => ReplayMode.Slowed,
        "exhausted" => ReplayMode.Exhausted,
        "down" => ReplayMode.Down,
        _ => throw new InvalidOperationException($"Feeds:Replay must be true, slowed, exhausted or down, got \"{text}\"."),
    };
}
