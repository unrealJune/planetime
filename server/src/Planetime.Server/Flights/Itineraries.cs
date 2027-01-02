using System.Collections.Concurrent;
using Planetime.Server.Feeds;
using Planetime.Server.Reference;

namespace Planetime.Server.Flights;

/// <summary>
/// The routes of the flights in sight, at hand without waiting. Estimates need thousands at once and routes come from files
/// on the network, so they are looked up one after the other behind everybody's back.
/// </summary>
public sealed class Itineraries(Routes routes, Airlines airlines, TimeProvider clock, ILogger<Itineraries> logger)
{
    private const int Most = 60_000;
    private static readonly TimeSpan KeepNone = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan KeepRoute = TimeSpan.FromHours(12);
    /// <summary>A view of the world has hundreds of airlines, and nobody is in a hurry for their files.</summary>
    private static readonly TimeSpan BetweenFiles = TimeSpan.FromMilliseconds(200);

    private readonly ConcurrentDictionary<string, Itinerary> _known = new();
    private readonly ConcurrentQueue<(string Callsign, bool MayLoad)> _wanted = new();
    private int _working;

    /// <summary>The airports a flight calls at, or null when it has no known route. False when that isn't known yet.</summary>
    public bool TryFind(string callsign, out IReadOnlyList<Airport>? stops)
    {
        var found = _known.TryGetValue(callsign, out var itinerary) && !itinerary.Pending;
        stops = found ? itinerary!.Stops : null;
        return found;
    }

    /// <summary>Has routes looked up that aren't at hand.</summary>
    /// <param name="aircraft">Whose.</param>
    /// <param name="lookedAt">Whether somebody sees these. Only then is an airline's file fetched that isn't in memory.</param>
    public void Want(IEnumerable<Aircraft> aircraft, bool lookedAt)
    {
        var now = clock.GetUtcNow();
        foreach (var callsign in aircraft.Select(each => each.Callsign).OfType<string>())
        {
            if (_known.TryGetValue(callsign, out var old))
            {
                if (old.Pending || old.Until > now || !_known.TryRemove(new(callsign, old))) continue;
            }
            if (_known.TryAdd(callsign, new Itinerary(null, now, Pending: true))) _wanted.Enqueue((callsign, lookedAt));
        }
        if (!_wanted.IsEmpty && Interlocked.Exchange(ref _working, 1) == 0) _ = Task.Run(WorkAsync);
    }

    private async Task WorkAsync()
    {
        do
        {
            try
            {
                while (_wanted.TryDequeue(out var next)) await FindAsync(next.Callsign, next.MayLoad);
            }
            finally
            {
                Interlocked.Exchange(ref _working, 0);
            }
        }
        // Somebody may have come after the last one was done, and found this still at work.
        while (!_wanted.IsEmpty && Interlocked.Exchange(ref _working, 1) == 0);
    }

    private async Task FindAsync(string callsign, bool mayLoad)
    {
        // Registrations and the military have no airline, and asking about them would only tell who is there.
        var isAirline = callsign.Length > 3 && airlines.Find(callsign[..3]) is not null;
        var atHand = !isAirline || routes.IsAtHand(callsign);
        if (!atHand && !mayLoad)
        {
            _known.TryRemove(callsign, out _);
            return;
        }

        IReadOnlyList<Airport>? stops = null;
        try
        {
            if (isAirline) stops = await routes.FindAsync(callsign, CancellationToken.None);
            if (!atHand) await Task.Delay(BetweenFiles, clock);
        }
        catch (Exception error)
        {
            logger.LogWarning("A route could not be looked up: {Reason}", error.GetType().Name);
        }
        if (_known.Count > Most) _known.Clear();
        _known[callsign] = new Itinerary(stops, clock.GetUtcNow() + (stops is null ? KeepNone : KeepRoute), Pending: false);
    }

    private sealed record Itinerary(IReadOnlyList<Airport>? Stops, DateTimeOffset Until, bool Pending);
}
