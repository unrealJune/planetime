using System.Collections.Concurrent;
using Planetime.Server.Geo;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Feeds;

/// <summary>The <c>feed</c> object of an answer.</summary>
public sealed record FeedStatus(string State, string Source, long? AgeMs, int? RemainingToday, int? LimitToday);

/// <summary>What is known about a viewport, and when asking again can bring something new.</summary>
public sealed record LiveView(FeedStatus Feed, long RefreshAfterMs, List<Aircraft> Aircraft);

/// <summary>
/// Turns people looking at the map into as few upstream requests as possible. Nothing is asked unless someone
/// is looking; a viewport inside a circle that was just fetched costs nothing; and everyone who wants the same
/// circle waits for the same request.
/// </summary>
public sealed class LiveFeed
{
    // Long enough for a slow answer, short enough that the phone gets the last known sky instead of a spinner.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan KeepRegion = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RememberMiss = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    private readonly IReadOnlyList<Feed> _feeds;
    private readonly AircraftStore _store;
    private readonly FeedsOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<LiveFeed> _logger;

    private readonly Lock _gate = new();
    private readonly List<Region> _regions = [];
    private readonly ConcurrentDictionary<(LookupKind, string), Lookup> _lookups = new();

    public LiveFeed(IEnumerable<Feed> feeds, AircraftStore store, FeedsOptions options, TimeProvider clock, ILogger<LiveFeed> logger)
    {
        _feeds = [.. feeds];
        if (_feeds.Count == 0) throw new InvalidOperationException("Feeds:Sources has no enabled source.");
        (_store, _options, _clock, _logger) = (store, options, clock, logger);
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The sky in a viewport, refreshed first when it is time to.</summary>
    public async Task<LiveView> LookAsync(Bbox view, CancellationToken cancel)
    {
        Region region;
        Task? refresh;
        lock (_gate)
        {
            region = RegionFor(view);
            region.WantedAt = _clock.GetUtcNow();
            if (region.Refresh is null && IsDue(region)) region.Refresh = Task.Run(() => RefreshAsync(region), CancellationToken.None);
            refresh = region.Refresh;
        }

        if (refresh is not null)
        {
            // The request itself goes on if this caller leaves: others may be waiting for it.
            try { await refresh.WaitAsync(Patience, cancel); }
            catch (TimeoutException) { }
        }

        var fetchedAt = region.FetchedAt;
        var aircraft = _store.In(view, (aircraft, reportedAt) => IsCurrent(region, fetchedAt, aircraft, reportedAt));
        var status = Status(region);
        Measures.Shown(status, aircraft.Count);
        return new LiveView(status, RefreshAfter(region), aircraft);
    }

    /// <summary>
    /// Asks upstream for one aircraft. This may use the part of the allowance that polling leaves alone, and
    /// asks once for any number of callers. Returns false when nobody could be asked.
    /// </summary>
    public async Task<bool> LookUpAsync(LookupKind kind, string value, CancellationToken cancel)
    {
        foreach (var (key, old) in _lookups)
        {
            if (Now - old.At > RememberMiss.TotalMilliseconds) _lookups.TryRemove(key, out _);
        }

        var lookup = _lookups.GetOrAdd((kind, value), key => new Lookup(Now, new Lazy<Task<bool>>(() => Task.Run(() => AskAsync(key.Item1, key.Item2)))));
        try { return await lookup.Answer.Value.WaitAsync(Patience, cancel); }
        catch (TimeoutException) { return false; }
    }

    private async Task<bool> AskAsync(LookupKind kind, string value)
    {
        foreach (var feed in _feeds.Where(feed => feed.CanLookUp(kind) && !feed.Failing && feed.Allowance is not { Limit: not null, Remaining: <= 0 }))
        {
            try
            {
                _store.Apply(await feed.LookUpAsync(kind, value, CancellationToken.None), Now);
                return true;
            }
            catch (FeedException) { }
        }
        // Nobody answered, so the next person to ask should get a fresh try.
        _lookups.TryRemove((kind, value), out _);
        return false;
    }

    /// <summary>Of the circles that cover the viewport: a fresh one, else one being fetched, else the newest, else a new one.</summary>
    private Region RegionFor(Bbox view)
    {
        var now = _clock.GetUtcNow();
        _regions.RemoveAll(region => region.Refresh is null && now - region.WantedAt > KeepRegion);

        var wanted = Circle.For(view, _feeds.Max(feed => feed.MaxRadiusNm));
        var covering = _regions
            .Where(region => region.Circle.Covers(view) || (!wanted.Covers(view) && region.Circle.StandsInFor(wanted)))
            .OrderBy(region => region.FetchedAt is not null && !IsDue(region) ? 0 : region.Refresh is not null ? 1 : 2)
            .ThenByDescending(region => region.FetchedAt ?? 0)
            .FirstOrDefault();
        if (covering is not null) return covering;

        var added = new Region(wanted);
        _regions.Add(added);
        return added;
    }

    private bool IsDue(Region region)
    {
        if (Pick() is not { } feed) return false;
        return region.FetchedAt is not { } fetchedAt || Now >= fetchedAt + Pace.For(feed.Allowance, _options).Interval!.Value.TotalMilliseconds;
    }

    /// <summary>The first source that works and has allowance left for polling.</summary>
    private Feed? Pick(ICollection<Feed>? except = null) =>
        _feeds.FirstOrDefault(feed => except?.Contains(feed) != true && !feed.Failing && Pace.For(feed.Allowance, _options).Interval is not null);

    private async Task RefreshAsync(Region region)
    {
        try
        {
            List<Feed> tried = [];
            while (Pick(tried) is { } feed)
            {
                tried.Add(feed);
                try
                {
                    var circle = region.Circle with { RadiusNm = Math.Min(region.Circle.RadiusNm, feed.MaxRadiusNm) };
                    var seen = await feed.AroundAsync(circle, CancellationToken.None);
                    var now = Now;
                    _store.Apply(seen, now);
                    (region.FetchedAt, region.Source) = (now, feed);
                    _logger.LogDebug("{Source} reported {Count} aircraft; {Remaining} requests left today", feed.Name, seen.Count, feed.Allowance.Remaining);
                    return;
                }
                catch (FeedException) { }
            }
        }
        finally
        {
            lock (_gate) region.Refresh = null;
        }
    }

    /// <summary>
    /// An aircraft missing from the newest answer has landed or left coverage, so it is not shown. Beyond the
    /// circle (a viewport too big for one), what other viewports brought in the last minute still counts.
    /// </summary>
    private bool IsCurrent(Region region, long? fetchedAt, Aircraft aircraft, long reportedAt)
    {
        if (aircraft.OnGround && aircraft.Speed is null or 0) return false;
        if (fetchedAt is not { } since) return reportedAt >= Now - KeepRegion.TotalMilliseconds;
        return reportedAt >= since || (reportedAt >= since - 60_000 && !region.Circle.Contains(aircraft.Lat, aircraft.Lon));
    }

    private FeedStatus Status(Region region)
    {
        var working = Pick();
        var feed = working ?? region.Source ?? _feeds[0];
        var allowance = feed.Allowance;
        var state = working is null
            ? _feeds.Any(candidate => candidate.Failing) ? "down" : "exhausted"
            : Pace.For(allowance, _options).Slowed ? "slowed" : "live";
        return new FeedStatus(
            state,
            region.Source?.Name ?? feed.Name,
            region.FetchedAt is { } at ? Math.Max(0, Now - at) : null,
            allowance.Limit is null ? null : allowance.Remaining,
            allowance.Limit);
    }

    private long RefreshAfter(Region region)
    {
        TimeSpan wait;
        if (Pick() is { } feed)
        {
            var due = (region.FetchedAt ?? Now) + (long)Pace.For(feed.Allowance, _options).Interval!.Value.TotalMilliseconds;
            wait = TimeSpan.FromMilliseconds(due - Now);
        }
        else
        {
            var now = _clock.GetUtcNow();
            wait = _feeds.Min(candidate => candidate.Failing ? candidate.RetryAt : candidate.Allowance.ResetAt) - now;
            // A phone that was told to wait until midnight would miss a key being added, or a restart.
            if (wait > LongestWait) wait = LongestWait;
        }
        return Math.Max(500, (long)wait.TotalMilliseconds);
    }

    private sealed class Region(Circle circle)
    {
        public Circle Circle { get; } = circle;
        public DateTimeOffset WantedAt { get; set; }
        public Task? Refresh { get; set; }
        public long? FetchedAt { get; set; }
        public Feed? Source { get; set; }
    }

    private sealed record Lookup(long At, Lazy<Task<bool>> Answer);
}
