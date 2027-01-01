using System.Text.Json;
using System.Text.Json.Serialization;
using Planetime.Server.Feeds;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Aero;

/// <summary>The two AeroAPI requests this server makes. The shapes follow FlightAware's OpenAPI document.</summary>
public sealed class AeroApi(AeroOptions options, AeroLedger ledger, IHttpClientFactory clients, ILogger<AeroApi> logger)
{
    public const string ClientName = "aeroapi";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>Every recent and upcoming flight under a callsign, or null when AeroAPI was not or could not be asked.</summary>
    public async Task<IReadOnlyList<AeroFlight>?> FlightsAsync(string callsign, CancellationToken cancel) =>
        (await AskAsync<FlightsAnswer>($"flights/{Uri.EscapeDataString(callsign)}?ident_type=designator&max_pages=1", options.FlightCostUsd, "flight", cancel))?.Flights;

    /// <summary>Where a flight has been since takeoff, oldest first.</summary>
    public async Task<IReadOnlyList<TrailPoint>?> TrackAsync(string flightId, CancellationToken cancel)
    {
        var answer = await AskAsync<TrackAnswer>($"flights/{Uri.EscapeDataString(flightId)}/track", options.TrackCostUsd, "track", cancel);
        return answer?.Positions?
            .Select(p => new TrailPoint(Math.Round(p.Longitude, 5), Math.Round(p.Latitude, 5), p.Altitude * 100, p.Timestamp.ToUnixTimeMilliseconds()))
            .OrderBy(point => point.At)
            .ToList();
    }

    private async Task<T?> AskAsync<T>(string path, decimal cost, string what, CancellationToken cancel) where T : class
    {
        if (!options.Enabled) return null;
        if (ledger.Spend(cost) is var spending and not Spending.Allowed)
        {
            Measures.AeroRequest(what, spending.ToString().ToLowerInvariant());
            return null;
        }

        var outcome = "failed";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.BaseUrl.TrimEnd('/')}/{path}");
            request.Headers.TryAddWithoutValidation("x-apikey", options.ApiKey);
            using var response = await clients.CreateClient(ClientName).SendAsync(request, cancel);
            if (response.IsSuccessStatusCode)
            {
                var answer = await response.Content.ReadFromJsonAsync<T>(Json, cancel);
                outcome = "ok";
                return answer;
            }
            outcome = "refused";
            logger.LogWarning("AeroAPI answered {Status} for a {What}", (int)response.StatusCode, what);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException)
        {
            logger.LogWarning("AeroAPI could not be read for a {What}: {Reason}", what, error.GetType().Name);
        }
        finally
        {
            Measures.AeroRequest(what, outcome);
        }
        return null;
    }

    private sealed record FlightsAnswer(List<AeroFlight>? Flights);

    private sealed record TrackAnswer(List<Position>? Positions);

    /// <summary><c>altitude</c> is in hundreds of feet.</summary>
    private sealed record Position(double Latitude, double Longitude, int Altitude, DateTimeOffset Timestamp);
}

public sealed record AeroFlight
{
    public string FaFlightId { get; init; } = "";
    public string? Registration { get; init; }
    public bool Cancelled { get; init; }
    public string? Status { get; init; }
    public AeroPlace? Origin { get; init; }
    public AeroPlace? Destination { get; init; }
    public string? Route { get; init; }
    /// <summary>Hundreds of feet.</summary>
    public int? FiledAltitude { get; init; }
    public List<string>? Codeshares { get; init; }
    public List<string>? CodesharesIata { get; init; }
    public string? GateOrigin { get; init; }
    public string? GateDestination { get; init; }
    public string? TerminalOrigin { get; init; }
    public string? TerminalDestination { get; init; }
    public string? BaggageClaim { get; init; }

    // Out of the gate, off the ground, on the ground, in to the gate.
    public DateTimeOffset? ScheduledOut { get; init; }
    public DateTimeOffset? EstimatedOut { get; init; }
    public DateTimeOffset? ActualOut { get; init; }
    public DateTimeOffset? ScheduledOff { get; init; }
    public DateTimeOffset? EstimatedOff { get; init; }
    public DateTimeOffset? ActualOff { get; init; }
    public DateTimeOffset? ScheduledOn { get; init; }
    public DateTimeOffset? EstimatedOn { get; init; }
    public DateTimeOffset? ActualOn { get; init; }
    public DateTimeOffset? ScheduledIn { get; init; }
    public DateTimeOffset? EstimatedIn { get; init; }
    public DateTimeOffset? ActualIn { get; init; }

    /// <summary>
    /// The instance an aircraft is flying, out of a callsign's fortnight: the one in the air, preferably by this very
    /// airframe. An aircraft that is taxiing counts as flying from gate to gate.
    /// </summary>
    public static AeroFlight? Current(IEnumerable<AeroFlight> flights, string? registration, bool onGround) => flights
        .Where(flight => !flight.Cancelled && flight.FaFlightId != "")
        .Where(flight => flight is { ActualOff: not null, ActualOn: null } || (onGround && flight is { ActualOut: not null, ActualIn: null }))
        .OrderByDescending(flight => registration is not null && Plain(flight.Registration) == Plain(registration))
        .ThenByDescending(flight => flight.ActualOff ?? flight.ActualOut)
        .FirstOrDefault();

    private static string? Plain(string? registration) => registration?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
}

public sealed record AeroPlace(string? CodeIcao, string? CodeIata, string? Code);
