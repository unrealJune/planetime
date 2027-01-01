using System.Collections.Concurrent;
using Planetime.Server.Feeds;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Aero;

/// <summary>The <c>plan</c> object of an answer. See docs/API.md.</summary>
public sealed record FlightPlan(string Source, string? Status, PlanStop Departure, PlanStop Arrival, string? FiledRoute, int? FiledAltitude, IReadOnlyList<string> Codeshares);

public sealed record PlanStop(long? Scheduled, long? Estimated, long? Actual, string? Terminal, string? Gate, string? Baggage);

/// <summary>A filed flight: what the app shows, where it goes, and where it has been.</summary>
public sealed record FiledFlight(FlightPlan Plan, string? Origin, string? Destination, IReadOnlyList<TrailPoint> Track);

/// <summary>
/// Plans for flights somebody has opened. Everything AeroAPI says is held in memory only, for a day at most, so
/// nothing of theirs outlives the 30 days the license allows or reaches a disk.
/// </summary>
public sealed class FlightPlans(AeroOptions options, AeroApi api, TimeProvider clock)
{
    private static readonly TimeSpan KeepPlan = TimeSpan.FromMinutes(5);
    // A flight FlightAware does not know, or a refusal, is not worth paying for every five minutes.
    private static readonly TimeSpan KeepNothing = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan KeepTrack = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<(string Callsign, string? Registration), Kept<FiledFlight?>> _plans = new();
    private readonly ConcurrentDictionary<string, Kept<IReadOnlyList<TrailPoint>?>> _tracks = new();

    public bool Enabled => options.Enabled;

    public async Task<FiledFlight?> FindAsync(string callsign, Aircraft aircraft, CancellationToken cancel)
    {
        if (!Enabled) return null;
        var now = clock.GetUtcNow();
        Forget(_plans, now);
        Forget(_tracks, now);
        Measures.Cache("plans", hit: _plans.ContainsKey((callsign, aircraft.Registration)));
        var kept = _plans.GetOrAdd((callsign, aircraft.Registration), key => new Kept<FiledFlight?>(now + KeepPlan, new(() => FetchAsync(key, aircraft.OnGround))));
        return await kept.Value.Value.WaitAsync(cancel);
    }

    private async Task<FiledFlight?> FetchAsync((string Callsign, string? Registration) key, bool onGround)
    {
        // Nothing here may fail the request that wanted the plan; it does without.
        var flights = await api.FlightsAsync(key.Callsign, CancellationToken.None);
        if (flights is null || AeroFlight.Current(flights, key.Registration, onGround) is not { } flight)
        {
            if (_plans.TryGetValue(key, out var kept)) _plans[key] = kept with { Until = clock.GetUtcNow() + KeepNothing };
            return null;
        }

        var track = _tracks.GetOrAdd(flight.FaFlightId, id => new(clock.GetUtcNow() + KeepTrack, new(() => api.TrackAsync(id, CancellationToken.None))));
        return new FiledFlight(Describe(flight), flight.Origin?.CodeIcao ?? flight.Origin?.Code, flight.Destination?.CodeIcao ?? flight.Destination?.Code, await track.Value.Value ?? []);
    }

    private static FlightPlan Describe(AeroFlight flight) => new(
        "FlightAware AeroAPI",
        flight.Status,
        new PlanStop(
            Ms(flight.ScheduledOut ?? flight.ScheduledOff), Ms(flight.EstimatedOut ?? flight.EstimatedOff), Ms(flight.ActualOut ?? flight.ActualOff),
            flight.TerminalOrigin, flight.GateOrigin, null),
        new PlanStop(
            Ms(flight.ScheduledIn ?? flight.ScheduledOn), Ms(flight.EstimatedIn ?? flight.EstimatedOn), Ms(flight.ActualIn ?? flight.ActualOn),
            flight.TerminalDestination, flight.GateDestination, flight.BaggageClaim),
        flight.Route,
        flight.FiledAltitude * 100,
        flight.CodesharesIata is { Count: > 0 } iata ? iata : flight.Codeshares ?? []);

    private static long? Ms(DateTimeOffset? time) => time?.ToUnixTimeMilliseconds();

    private static void Forget<TKey, T>(ConcurrentDictionary<TKey, Kept<T>> cache, DateTimeOffset now) where TKey : notnull
    {
        foreach (var (key, kept) in cache)
        {
            if (kept.Until <= now) cache.TryRemove(key, out _);
        }
    }

    private sealed record Kept<T>(DateTimeOffset Until, Lazy<Task<T>> Value);
}
