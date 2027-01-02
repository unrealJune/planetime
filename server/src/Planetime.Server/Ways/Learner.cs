using System.Diagnostics;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Swim;

namespace Planetime.Server.Ways;

/// <summary>
/// Learns from every airline flight that is over which way it took, behind everybody's back. What was guessed, and whoever
/// isn't an airline are left out, and so is everybody whom a source leaves out.
/// </summary>
public sealed class Learner(
    KnownWays known, WaysFile file, Corridors corridors, CorridorsFile corridorsFile, AircraftStore store, Borders borders, IEnumerable<Feed> feeds, SwimClient swim, Routes routes, Airlines airlines, Airports airports,
    TimeProvider clock, ILogger<Learner> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromHours(1);
    /// <summary>An airline's file is fetched at most once a day, and nobody is in a hurry for it.</summary>
    private static readonly TimeSpan BetweenFiles = TimeSpan.FromSeconds(1);

    /// <summary>Our own service forgets an aircraft 10 minutes after it was last seen, and its way with it.</summary>
    private static readonly TimeSpan LookOverEvery = TimeSpan.FromMinutes(4);
    private static readonly long Over = (long)TimeSpan.FromMinutes(4).TotalMilliseconds;
    /// <summary>The other half of a flight that came over the border can be this old.</summary>
    private static readonly long LongestFlight = (long)TimeSpan.FromHours(18).TotalMilliseconds;
    private const int MostHalves = 6_000;

    private readonly Feed? _own = feeds.FirstOrDefault(feed => feed is { Unhurried: true, CoversEverything: false });
    /// <summary>Who was in the air over our own service's area when that was last looked over.</summary>
    private HashSet<string> _flying = [];
    /// <summary>The first half of flights that have left that area.</summary>
    private readonly Dictionary<string, (Leg Leg, TrailPoint[] Trail)> _halves = [];
    /// <summary>When each callsign's last flight that was learned from ended. One can look over and go on, and is still one flight.</summary>
    private readonly Dictionary<string, long> _learned = [];
    /// <summary>Until when each callsign's flight is already in the corridors. It can come in two halves, or twice.</summary>
    private readonly Dictionary<string, long> _passed = [];
    private Circle[] _circles = [];
    private DateTimeOffset _lookOverAt, _saveAt;
    private long _saved, _savedCorridors;

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        // The server need not wait for this to start.
        await Task.Yield();
        // Nobody waits for these, and they would bury the traces of what somebody waited for.
        using var untraced = new Activity("learn").SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None).Start();
        file.Load(known);
        corridorsFile.Load(corridors);
        (_saved, _savedCorridors, _saveAt) = (known.Changes, corridors.Changes, clock.GetUtcNow() + SaveEvery);
        store.KeepFinished = true;
        if (known.Pairs > 0) logger.LogInformation("Knows the usual ways between {Pairs} pairs of airports, and where {Callsigns} callsigns go", known.Pairs, known.Callsigns);
        if (corridors.Count is > 0 and var places) logger.LogInformation("Knows {Places} places on air corridors", places);
        while (true)
        {
            await Task.Delay(Every, clock, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stopping.IsCancellationRequested) return;
            try
            {
                await StepAsync(stopping);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception error)
            {
                // It can do without, and the rest of the server must not stop for it.
                logger.LogError("Could not learn from some flights: {Reason}", error.GetType().Name);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancel)
    {
        await base.StopAsync(cancel);
        Save();
    }

    internal async Task StepAsync(CancellationToken stopping)
    {
        foreach (var (callsign, trail) in store.TakeFinished())
        {
            // Over there our own service tells more, and is asked below.
            if (!borders.IsKept(trail[^1].Lat, trail[^1].Lon)) await LearnAsync(callsign, trail, stopping);
        }
        if (_own is not null && clock.GetUtcNow() >= _lookOverAt)
        {
            _lookOverAt = clock.GetUtcNow() + LookOverEvery;
            await LookOverAsync(_own, stopping);
        }
        if (clock.GetUtcNow() >= _saveAt) Save();
    }

    private void Save()
    {
        _saveAt = clock.GetUtcNow() + SaveEvery;
        foreach (var (callsign, at) in _learned)
        {
            if (Now - at > LongestFlight) _learned.Remove(callsign);
        }
        foreach (var (callsign, at) in _passed)
        {
            if (Now - at > LongestFlight) _passed.Remove(callsign);
        }
        if (known.Changes != _saved)
        {
            _saved = known.Changes;
            known.Tidy();
            file.Save(known);
        }
        if (corridors.Changes == _savedCorridors) return;
        corridors.Tidy();
        _savedCorridors = corridors.Changes;
        corridorsFile.Save(corridors);
    }

    /// <summary>One flight that others have seen land.</summary>
    private async Task LearnAsync(string callsign, IReadOnlyList<TrailPoint> trail, CancellationToken stopping)
    {
        if (FlightNumbers.Read(callsign, airlines) is null) return;
        var flight = Flown.LastFlight(trail);
        if (flight.Count < 2) return;
        Pass(callsign, flight);
        if (IsLearned(callsign, flight)) return;

        // It may have set out where our own service saw it.
        if (_halves.TryGetValue(callsign, out var half) && half.Trail[^1].At is var until && until < flight[^1].At && flight[0].At - half.Trail[0].At < LongestFlight)
        {
            _halves.Remove(callsign);
            // Near the border both can have seen it.
            if (Learn(callsign, half.Leg, [.. half.Trail, .. flight.SkipWhile(point => point.At <= until)])) return;
        }

        var stops = routes.IsAtHand(callsign) ? await routes.FindAsync(callsign, stopping) : null;
        if (stops is null && !routes.IsAtHand(callsign))
        {
            stops = await routes.FindAsync(callsign, stopping);
            await Task.Delay(BetweenFiles, clock, stopping);
        }
        if (stops is not null && Flown.Which(Legs.Of(stops), flight) is { } listed)
        {
            Learn(callsign, listed, flight);
            return;
        }
        if (Flown.Seen(airports, flight) is { } seen)
        {
            if (Learn(callsign, seen, flight)) known.LearnCallsign(callsign, seen);
            return;
        }
        // Having seen where it goes more than once, less of a flight will do.
        if (Flown.Which(known.LegsOf(callsign), flight) is { } habit) Learn(callsign, habit, flight);
    }

    /// <summary>A corridor is where flights were, wherever they came from, so this needs no airports.</summary>
    private void Pass(string callsign, IReadOnlyList<TrailPoint> flight)
    {
        var since = _passed.GetValueOrDefault(callsign);
        corridors.Learn([.. flight.SkipWhile(point => point.At < since)]);
        _passed[callsign] = Math.Max(since, flight[^1].At);
    }

    private bool Learn(string callsign, Leg leg, IReadOnlyList<TrailPoint> flight)
    {
        if (!known.Learn(leg, flight)) return false;
        _learned[callsign] = flight[^1].At;
        return true;
    }

    /// <summary>Whether this is the flight that was learned from last, seen again after it had been silent.</summary>
    private bool IsLearned(string callsign, IReadOnlyList<TrailPoint> flight) => _learned.TryGetValue(callsign, out var until) && flight[0].At < until;

    /// <summary>Asks our own service who is there, and about everybody who was in the air last time and has landed or left.</summary>
    private async Task LookOverAsync(Feed own, CancellationToken stopping)
    {
        if (_circles.Length == 0) _circles = Circles(own);
        Dictionary<string, Aircraft> there = [];
        try
        {
            foreach (var circle in _circles)
            {
                foreach (var aircraft in await own.AroundAsync(circle, stopping, ahead: true))
                {
                    if (aircraft.Callsign is { } callsign && own.Covers(aircraft.Lat, aircraft.Lon) && FlightNumbers.Read(callsign, airlines) is not null) there[callsign] = aircraft;
                }
            }
        }
        catch (FeedException)
        {
            return;
        }

        var now = Now;
        HashSet<string> flying = [];
        foreach (var (callsign, aircraft) in there)
        {
            if (!aircraft.OnGround && now - aircraft.PositionAt < Over) flying.Add(callsign);
            else if (_flying.Contains(callsign)) await AskAsync(callsign, stopping);
        }
        // Whoever left the area is no longer there to be asked about in a while.
        foreach (var callsign in _flying)
        {
            if (!there.ContainsKey(callsign)) await AskAsync(callsign, stopping);
        }
        _flying = flying;
    }

    private async Task AskAsync(string callsign, CancellationToken stopping)
    {
        if (await swim.FindAsync(callsign, stopping) is not { } filed) return;
        var flight = Flown.LastFlight(filed.Track);
        if (flight.Count < 2) return;
        Pass(callsign, flight);
        if (airports.Find(filed.Origin) is not { } from || airports.Find(filed.Destination) is not { } to || IsLearned(callsign, flight)) return;
        var leg = new Leg(from, to);
        if (!borders.IsKept(from.Lat, from.Lon) && store.Before(callsign, flight[0].At, LongestFlight) is { Count: > 0 } before) flight = [.. Flown.LastFlight(before), .. flight];
        if (Learn(callsign, leg, flight) || borders.IsKept(to.Lat, to.Lon)) return;

        foreach (var (old, half) in _halves)
        {
            if (Now - half.Trail[^1].At > LongestFlight) _halves.Remove(old);
        }
        if (_halves.Count < MostHalves) _halves[callsign] = (leg, [.. flight]);
    }

    /// <summary>The circles that somebody's area needs.</summary>
    private static Circle[] Circles(Feed feed) =>
        [.. Tiles.Over(new Bbox(-180, -85, 180, 85), feed.MaxRadiusNm).Where(tile => Spots(Tiles.SquareOf(tile)).Any(spot => feed.Covers(spot.Lat, spot.Lon)))];

    private static IEnumerable<(double Lat, double Lon)> Spots(Bbox box) =>
        from row in Enumerable.Range(0, 21)
        from column in Enumerable.Range(0, 21)
        select (box.South + (box.North - box.South) * row / 20, Sphere.WrapLongitude(box.West + box.Width * column / 20));
}
