using System.Diagnostics;
using Planetime.Server.Geo;
using Planetime.Server.Reference;

namespace Planetime.Server.Feeds;

/// <summary>
/// Keeps the busy parts of the world in memory, so that somebody who moves the map to Japan sees who is there at once.
/// It goes on all the time, but takes only turns that nobody waits for, and asks about no place more often than estimates
/// need to stay close to the truth. Whoever gives their data away for nothing is not asked for more than that.
/// </summary>
public sealed class World(LiveFeed feed, AircraftStore store, Borders borders, Airports airports, WorldMemory memory, FeedsOptions options, TimeProvider clock, ILogger<World> logger) : BackgroundService
{
    /// <summary>After any trouble. People who look may try again sooner, this can wait.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(10);
    /// <summary>
    /// A place is good for this long, if people have looked at it lately or not. After five minutes a guess is a few miles
    /// off at most, which nobody sees on a map of a country.
    /// </summary>
    private const double GoodWhereLookedAt = 2, GoodElsewhere = 5;
    private static readonly TimeSpan Lately = TimeSpan.FromMinutes(10);
    /// <summary>About as many are in the air for each airport, until a place has been asked about.</summary>
    private const int AircraftPerAirport = 5;

    private List<Region> _places = [];
    private Dictionary<Region, int> _airports = [];
    private DateTimeOffset _quietUntil, _saveAt;
    private long _began;
    private bool _changed;

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        // The server need not wait for this to start.
        await Task.Yield();
        // A trace shows what somebody waited for. Nobody waits for these, and tens of thousands a day would bury the others.
        // They are still counted.
        using var untraced = new Activity("world").SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None).Start();
        _airports = Places();
        _places = [.. _airports.Keys];
        _began = Now;
        Remember();
        while (!stopping.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await StepAsync(stopping);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // It can do without, and the rest of the server must not stop for it.
                logger.LogError("A part of the world could not be renewed: {Reason}", error.GetType().Name);
                _quietUntil = clock.GetUtcNow() + Quiet;
            }
            var left = TimeSpan.FromMilliseconds(options.World.IntervalMs) - Stopwatch.GetElapsedTime(started);
            await Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero, clock, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public override async Task StopAsync(CancellationToken cancel)
    {
        await base.StopAsync(cancel);
        if (_changed) Save();
    }

    private async Task StepAsync(CancellationToken stopping)
    {
        var now = clock.GetUtcNow();
        if (_changed && now >= _saveAt) Save();
        var after = TimeSpan.FromMinutes(options.World.MinutesAfterLook);
        var watched = after <= TimeSpan.Zero || Now - feed.LookedAt < after.TotalMilliseconds;
        if (!watched || now < _quietUntil) return;

        var renewed = feed.IsTroubled ? false : await feed.RenewAsync(_places, Urgency, stopping);
        if (renewed is false) _quietUntil = clock.GetUtcNow() + Quiet;
        if (renewed is true) _changed = true;
    }

    /// <summary>
    /// 0 for a place that is still good. What people looked at lately comes first. The rest takes turns: with the square of
    /// the age, a place with four times as many aircraft comes up twice as often, which keeps the most of them fresh.
    /// </summary>
    private double Urgency(Region place)
    {
        // Nobody can be guessed in a place that was never asked about, as if that had been half an hour ago.
        var minutes = (Now - (place.FetchedAt ?? _began - (long)Estimates.Longest.TotalMilliseconds)) / 60_000.0;
        // A place that was empty last time is still tried now and then.
        var aircraft = place.Count ?? _airports[place] * AircraftPerAirport;
        var lately = Now - place.WantedAt < Lately.TotalMilliseconds;
        if (minutes < (lately ? GoodWhereLookedAt : GoodElsewhere)) return 0;
        return (aircraft + 0.2) * minutes * minutes + (lately ? 1e9 : 0);
    }

    /// <summary>
    /// The pieces of the net worth asking about, with the number of their airports. Receivers stand on land and see about as
    /// far as a circle reaches, so where there is no airport in it there is nobody to see: an ocean, mostly.
    /// </summary>
    private Dictionary<Region, int> Places()
    {
        var served = airports.All.Where(airport => airport.Iata is not null).ToList();
        return Tiles.Over(new Bbox(-180, -85, 180, 85), LiveFeed.WideRadiusNm)
            .SelectMany(feed.Pieces)
            // Our own service has its part of the world in memory already.
            .Where(piece => !piece.Feeds[0].Unhurried)
            .Select(piece => (piece, count: served.Count(airport =>
                Math.Abs(airport.Lat - piece.Circle.Lat) * 60 <= piece.Circle.RadiusNm && piece.Circle.Contains(airport.Lat, airport.Lon) && borders.Of(airport.Lat, airport.Lon) >= piece.Lead)))
            .Where(place => place.count > 0)
            .ToDictionary(place => place.piece, place => place.count);
    }

    private void Remember()
    {
        var (places, reports) = memory.Load();
        foreach (var place in _places)
        {
            if (places.TryGetValue(WorldMemory.NameOf(place.Circle), out var count)) place.Count ??= count;
        }
        store.Restore(reports);
    }

    private void Save()
    {
        (_changed, _saveAt) = (false, clock.GetUtcNow() + SaveEvery);
        // Two sources can share a circle at a border. One number does for both.
        var counts = _places.Where(place => place.Count is not null).GroupBy(place => WorldMemory.NameOf(place.Circle)).ToDictionary(same => same.Key, same => same.Max(place => place.Count!.Value));
        memory.Save(counts, store.Recent());
    }
}
