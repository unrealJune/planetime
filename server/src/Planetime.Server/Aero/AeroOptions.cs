namespace Planetime.Server.Aero;

/// <summary>The <c>AeroApi</c> section. FlightAware is asked only when there is a key.</summary>
public sealed record AeroOptions
{
    public string ApiKey { get; init; } = "";
    public string BaseUrl { get; init; } = "https://aeroapi.flightaware.com/aeroapi";

    /// <summary>Spending stops here each calendar month (UTC).</summary>
    public decimal MonthlyBudgetUsd { get; init; } = 5;
    public int RequestsPerMinute { get; init; } = 10;

    /// <summary>What FlightAware charges for one result set of each kind.</summary>
    public decimal FlightCostUsd { get; init; } = 0.005m;
    public decimal TrackCostUsd { get; init; } = 0.012m;

    public bool Enabled => ApiKey != "";
}
