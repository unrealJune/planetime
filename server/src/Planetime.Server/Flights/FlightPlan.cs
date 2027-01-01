using Planetime.Server.Feeds;

namespace Planetime.Server.Flights;

/// <summary>Times in Unix milliseconds.</summary>
public sealed record PlanStop(long? Scheduled, long? Estimated, long? Actual);

public sealed record FlightPlan(string Source, string? Status, PlanStop Departure, PlanStop Arrival, string? FiledRoute, int? FiledAltitude);

/// <summary>A plan with what it says about the rest of the sheet: the airports' codes, and where the flight has been.</summary>
public sealed record FiledFlight(FlightPlan Plan, string? Origin, string? Destination, IReadOnlyList<TrailPoint> Track);
