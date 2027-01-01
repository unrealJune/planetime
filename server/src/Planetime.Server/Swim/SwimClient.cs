using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;

namespace Planetime.Server.Swim;

/// <summary>What the service in <c>swim/</c> knows besides positions. It answers in well under a millisecond, so nothing is kept here.</summary>
public sealed class SwimClient(SwimOptions options, IHttpClientFactory clients, ILogger<SwimClient> logger)
{
    public const string ClientName = "swim";

    public bool Enabled => options.Enabled;

    /// <summary>A flight's plan and where it has been. Null when there is none, or nobody answers: the sheet does without.</summary>
    public async Task<FiledFlight?> FindAsync(string callsign, CancellationToken cancel)
    {
        if (await AskAsync<Answer>($"v1/flight/{Uri.EscapeDataString(callsign.Trim())}", cancel) is not { Plan: { } plan } answer) return null;
        var described = new FlightPlan(SwimOptions.Name, Words(plan.Status), Stop(plan.Departure), Stop(plan.Arrival), plan.Route, plan.Altitude);
        return new FiledFlight(described, plan.Origin, plan.Destination, [.. (answer.Trail ?? []).Select(Point).OfType<TrailPoint>()]);
    }

    public Task<SwimStatus?> StatusAsync(CancellationToken cancel) => AskAsync<SwimStatus>("v1/status", cancel);

    private async Task<T?> AskAsync<T>(string path, CancellationToken cancel) where T : class
    {
        if (!Enabled) return null;
        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync($"{options.Url.TrimEnd('/')}/{path}", cancel);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancel);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException || (error is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // Without the address asked for, which names the flight.
            logger.LogWarning("SWIM could not be read: {Reason}", error.GetType().Name);
            return null;
        }
    }

    private static string? Words(string? status) => status switch
    {
        "scheduled" => "Scheduled",
        "en-route" => "En route",
        "landed" => "Landed",
        "canceled" => "Canceled",
        _ => null,
    };

    private static PlanStop Stop(Times? times) => new(times?.Scheduled, times?.Estimated, times?.Actual);

    /// <summary><c>[seconds, latitude, longitude, feet or null]</c>.</summary>
    private static TrailPoint? Point(double?[] point) =>
        point is [{ } at, { } lat, { } lon, var altitude] ? new TrailPoint(lon, lat, (int?)altitude, (long)at * 1000) : null;

    private sealed record Answer(Plan? Plan, double?[][]? Trail);

    private sealed record Plan(string? Status, string? Origin, string? Destination, Times? Departure, Times? Arrival, int? Altitude, string? Route);

    private sealed record Times(long? Scheduled, long? Estimated, long? Actual);
}

/// <summary>How the service is doing. Only counts, so all of it may be reported.</summary>
public sealed record SwimStatus(long Now, int Aircraft, int Flights, long Moves, long Withheld, long Refused, long Broken, IReadOnlyDictionary<string, SwimFeed> Feeds);

public sealed record SwimFeed(long Messages, long Bytes, [property: JsonPropertyName("last")] long LastAt);
