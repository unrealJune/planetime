using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Flights;

/// <summary>The <c>OpenSky</c> section.</summary>
public sealed record OpenSkyOptions
{
    /// <summary>Off, because OpenSky has a say in who uses it and for what: see docs/DATA-SOURCES.md.</summary>
    public bool Enabled { get; init; }
    public string BaseUrl { get; init; } = "https://opensky-network.org/api";
}

/// <summary>
/// Where a flight was before this server saw it, from the OpenSky Network. It is asked when somebody opens an aircraft whose
/// trail begins in the air: once for each flight, one at a time, and nobody waits for it. When that flight is over, the server
/// learns from it as from any other. It is never asked about a flight that our own service knows or that is in its area.
/// Without an account about 100 questions a day are free, and when they are used up trails begin where they were first seen.
/// </summary>
public sealed class OpenSky(OpenSkyOptions options, AircraftStore store, Borders borders, IHttpClientFactory clients, TimeProvider clock, ILogger<OpenSky> logger)
{
    public const string ClientName = "opensky";
    private const int CruisingFt = 10_000;
    private const double FeetInMeter = 3.28084;
    /// <summary>They add a point for every turn and climb, and at least every 15 minutes: whatever is that far apart at one height went straight.</summary>
    private static readonly long Straight = (long)TimeSpan.FromMinutes(16).TotalMilliseconds, Apart = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
    private const int LevelFt = 500;
    private static readonly TimeSpan RestAfterFault = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RestWhenSpent = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, bool> _asking = new();
    private readonly SemaphoreSlim _turn = new(1);
    private long _restUntil;

    public bool Enabled => options.Enabled;

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Asks for what is missing. Returns whether it is on its way.</summary>
    /// <param name="seen">The aircraft, as this server knows it.</param>
    public bool Ask(Sighting seen)
    {
        var aircraft = seen.Aircraft;
        if (!Enabled || seen.PastAsked || aircraft.OnGround || seen.Trail is not [{ Altitude: >= CruisingFt }, ..] || borders.IsKept(aircraft.Lat, aircraft.Lon)) return false;
        if (_asking.ContainsKey(aircraft.Hex)) return true;
        if (Now < Interlocked.Read(ref _restUntil)) return false;
        if (_asking.TryAdd(aircraft.Hex, true)) _ = Task.Run(() => AskAsync(aircraft.Hex, aircraft.Callsign), CancellationToken.None);
        return true;
    }

    private async Task AskAsync(string hex, string? callsign)
    {
        await _turn.WaitAsync();
        try
        {
            if (Now < Interlocked.Read(ref _restUntil)) return;
            using var response = await clients.CreateClient(ClientName).GetAsync($"{options.BaseUrl}/tracks/all?icao24={hex}&time=0");
            if (response.StatusCode is HttpStatusCode.TooManyRequests)
            {
                Rest(Seconds(response) is { } wait ? TimeSpan.FromSeconds(wait) : RestWhenSpent, "its free questions for today are used up");
                return;
            }
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NotFound)) throw new HttpRequestException(null, null, response.StatusCode);
            var past = response.StatusCode is HttpStatusCode.OK ? Read(await response.Content.ReadAsByteArrayAsync(), hex, callsign, Now) : [];
            store.Complete(hex, callsign, Fill(past).FindAll(point => !borders.IsKept(point.Lat, point.Lon)));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            Rest(RestAfterFault, error is HttpRequestException { StatusCode: { } status } ? $"HTTP {(int)status}" : error.GetType().Name);
        }
        finally
        {
            _turn.Release();
            _asking.TryRemove(hex, out _);
        }
    }

    private void Rest(TimeSpan time, string reason)
    {
        Interlocked.Exchange(ref _restUntil, Now + (long)time.TotalMilliseconds);
        logger.LogWarning("OpenSky is left alone for {Minutes} minutes: {Reason}", Math.Ceiling(time.TotalMinutes), reason);
    }

    private static int? Seconds(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-Rate-Limit-Retry-After-Seconds", out var values) && int.TryParse(values.First(), out var seconds) && seconds is > 0 and <= 86_400 ? seconds : null;

    /// <summary>Their points are <c>[seconds, lat, lon, meters, track, onGround]</c>, and any of the numbers can be null. An answer about another flight is none.</summary>
    public static List<TrailPoint> Read(ReadOnlySpan<byte> json, string hex, string? callsign, long now)
    {
        var answer = JsonSerializer.Deserialize<Answer>(json, JsonSerializerOptions.Web);
        if (answer?.Path is null || answer.Icao24 != hex || (callsign is not null && answer.Callsign?.Trim() is { Length: > 0 } theirs && theirs != callsign)) return [];
        List<TrailPoint> points = new(answer.Path.Count);
        foreach (var point in answer.Path)
        {
            if (point is not [{ ValueKind: JsonValueKind.Number } at, { ValueKind: JsonValueKind.Number } lat, { ValueKind: JsonValueKind.Number } lon, var meters, _, var ground, ..]) continue;
            var time = (long)(at.GetDouble() * 1000);
            if (time > now || (points is [.., var last] && time <= last.At) || Math.Abs(lat.GetDouble()) > 90 || Math.Abs(lon.GetDouble()) > 180) continue;
            // Altimeters count in steps of 25 feet.
            int? feet = ground.ValueKind is not JsonValueKind.True && meters.ValueKind is JsonValueKind.Number ? (int)Math.Round(meters.GetDouble() * FeetInMeter / 25) * 25 : null;
            // Whatever came before it last stood on the ground was another flight.
            if (ground.ValueKind is JsonValueKind.True) points.Clear();
            points.Add(new TrailPoint(lon.GetDouble(), lat.GetDouble(), feet, time));
        }
        return points;
    }

    /// <summary>
    /// Puts points on the long straight parts, which they leave out. Without these it would look as if nobody had seen it there.
    /// </summary>
    public static List<TrailPoint> Fill(List<TrailPoint> points)
    {
        List<TrailPoint> filled = new(points.Count);
        foreach (var b in points)
        {
            if (filled is [.., var a] && b.At - a.At is var time && time > Apart && time <= Straight && a.Altitude is { } from && b.Altitude is { } to && Math.Abs(to - from) <= LevelFt)
            {
                var (course, length, parts) = (Sphere.Bearing(a.Lat, a.Lon, b.Lat, b.Lon), Sphere.Distance(a.Lat, a.Lon, b.Lat, b.Lon), (int)Math.Ceiling((double)time / Apart));
                for (var i = 1; i < parts; i++)
                {
                    var (lat, lon) = Sphere.Ahead(a.Lat, a.Lon, course, length * i / parts);
                    filled.Add(new TrailPoint(lon, lat, from + (to - from) * i / parts, a.At + time * i / parts));
                }
            }
            filled.Add(b);
        }
        return filled;
    }

    private sealed record Answer(string? Icao24, string? Callsign, List<List<JsonElement>>? Path);
}
