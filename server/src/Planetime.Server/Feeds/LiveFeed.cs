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
/// is looking; a viewport inside a circle that was just fetched costs nothing; everyone who wants the same
/// circle waits for the same request; and a viewport that everyone has left gives up its place in the line.
/// </summary>
public sealed class LiveFeed
{
    // Long enough for a slow answer, short enough that the phone gets the last known sky instead of a spinner.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan KeepRegion = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RememberMiss = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    /// <summary>A view of a whole country needs many requests. Aircraft hardly move on it, and glide in between.</summary>
    private static readonly TimeSpan WideInterval = TimeSpan.FromSeconds(30);
    private const int WideRadiusNm = 250;
    /// <summary>At most this many from a source that has to be asked slowly: what it allows in <see cref="WideInterval"/>, and some left over.</summary>
    private const int MostTiles = 24;
    private const int AheadAtOnce = 5;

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
    public Task<LiveView> LookAsync(Bbox view, CancellationToken cancel) =>
        IsWide(view) ? LookWideAsync(view, cancel) : LookOnceAsync(view, cancel);

    /// <summary>
    /// A view that one request can't fill. It comes in pieces, the middle first and one with each answer, until all of it
    /// is there. After that the pieces are renewed while nobody has to wait for them.
    /// </summary>
    private async Task<LiveView> LookWideAsync(Bbox view, CancellationToken cancel)
    {
        List<Region> regions = [];
        List<Refresh> awaited = [];
        bool filling;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            _regions.RemoveAll(region => region.Refresh is null && now - region.WantedAt > KeepRegion);
            var slow = 0;
            foreach (var tile in Tiles.Over(view, WideRadiusNm))
            {
                var region = _regions.Find(region => region.Circle == tile);
                if (region is null) _regions.Add(region = new Region(tile, Covering(tile.Lat, tile.Lon)));
                if (!region.Feeds[0].Unhurried && ++slow > MostTiles) continue;
                region.WantedAt = now;
                regions.Add(region);
            }

            foreach (var region in regions.Where(region => region.Refresh is null && Pick(region) is { Unhurried: true } && IsDue(region))) awaited.Add(Start(region));
            var missing = regions.FindAll(region => region.FetchedAt is null && Pick(region) is { Unhurried: false });
            filling = missing.Count > 1;
            if (missing is [var next, ..])
            {
                awaited.Add(next.Refresh ?? Start(next));
            }
            else
            {
                foreach (var region in regions.Where(region => region.Refresh is null && IsDue(region, WideInterval)).OrderBy(region => region.FetchedAt).Take(AheadAtOnce)) Start(region, ahead: true);
            }
            foreach (var refresh in awaited) refresh.Waiting++;
        }
        await Task.WhenAll(awaited.Select(refresh => WaitAsync(refresh, cancel)));

        var fetched = regions.Where(region => region.FetchedAt is not null).Select(region => (region.Circle, At: region.FetchedAt!.Value)).ToList();
        var aircraft = _store.In(view, (aircraft, reportedAt) => !IsParked(aircraft) && IsCurrent(fetched, aircraft, reportedAt));
        var status = Status(regions[0]);
        Measures.Shown(status, aircraft.Count);
        return new LiveView(status, filling ? 500 : Math.Max(RefreshAfter(regions[0]), _options.FastIntervalMs), aircraft);
    }

    /// <summary>
    /// Whether one circle is not enough, or would leave out what its source doesn't know. Never with a daily limit, which
    /// this would use up before noon.
    /// </summary>
    private bool IsWide(Bbox view)
    {
        if (_feeds.Any(feed => feed.Allowance.Limit is not null)) return false;
        var feeds = Covering(view.CentreLat, view.CentreLon);
        var circle = Circle.For(view, feeds.Max(feed => feed.MaxRadiusNm));
        if (!circle.Covers(view)) return true;
        return circle.RadiusNm > WideRadiusNm && !(feeds[0].Covers(view.South, view.West) && feeds[0].Covers(view.South, view.East) && feeds[0].Covers(view.North, view.West) && feeds[0].Covers(view.North, view.East));
    }

    private Refresh Start(Region region, bool ahead = false)
    {
        var refresh = region.Refresh = new Refresh { Ahead = ahead };
        refresh.Done = Task.Run(() => RefreshAsync(region, refresh), CancellationToken.None);
        return refresh;
    }

    private async Task<LiveView> LookOnceAsync(Bbox view, CancellationToken cancel)
    {
        Region region;
        Refresh? refresh;
        do
        {
            lock (_gate)
            {
                region = RegionFor(view);
                region.WantedAt = _clock.GetUtcNow();
                refresh = region.Refresh ?? (IsDue(region) ? Start(region) : null);
                if (refresh is not null) refresh.Waiting++;
            }
            if (refresh is not null) await WaitAsync(refresh, cancel);
        }
        // Everyone else left just before, and took its place in the line with them.
        while (refresh is { GivenUp: true });

        var fetchedAt = region.FetchedAt;
        var aircraft = _store.In(view, (aircraft, reportedAt) => IsCurrent(region, fetchedAt, aircraft, reportedAt));
        var status = Status(region);
        Measures.Shown(status, aircraft.Count);
        return new LiveView(status, RefreshAfter(region), aircraft);
    }

    private async Task WaitAsync(Refresh refresh, CancellationToken cancel)
    {
        try { await refresh.Done.WaitAsync(Patience, cancel); }
        // This caller gets the last known sky and comes back for the new one, so it is still wanted.
        catch (TimeoutException) { }
        catch (OperationCanceledException)
        {
            // Somebody moving the map leaves a viewport behind every half second. At one request a second, the one they
            // stop at would have to wait for all of those.
            bool last;
            lock (_gate) last = --refresh.Waiting == 0;
            if (last) await refresh.Left.CancelAsync();
            throw;
        }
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
        List<Feed> answered = [];
        foreach (var feed in _feeds.Where(feed => feed.CanLookUp(kind) && !feed.Failing && feed.Allowance is not { Limit: not null, Remaining: <= 0 }))
        {
            try
            {
                var found = await feed.LookUpAsync(kind, value, CancellationToken.None);
                // Whoever covers a place and did not know this aircraft there may have left it out on purpose.
                found.RemoveAll(aircraft => answered.Any(first => first.Covers(aircraft.Lat, aircraft.Lon)));
                _store.Apply(found, Now);
                answered.Add(feed);
                if (found.Count > 0 || feed.CoversEverything) return true;
            }
            catch (FeedException) { }
        }
        if (answered.Count > 0) return true;
        // Nobody answered, so the next person to ask should get a fresh try.
        _lookups.TryRemove((kind, value), out _);
        return false;
    }

    /// <summary>The sources that know a place. Where none does, the answer of any of them is as good.</summary>
    private List<Feed> Covering(double lat, double lon)
    {
        var covering = _feeds.Where(feed => feed.Covers(lat, lon)).ToList();
        return covering.Count > 0 ? covering : [.. _feeds];
    }

    /// <summary>Of the circles that cover the viewport: a fresh one, else one being fetched, else the newest, else a new one.</summary>
    private Region RegionFor(Bbox view)
    {
        var now = _clock.GetUtcNow();
        _regions.RemoveAll(region => region.Refresh is null && now - region.WantedAt > KeepRegion);

        var feeds = Covering(view.CentreLat, view.CentreLon);
        var wanted = Circle.For(view, feeds.Max(feed => feed.MaxRadiusNm));
        var covering = _regions
            // Across a border somebody else has to be asked, even inside a circle that reaches over it.
            .Where(region => region.Feeds[0] == feeds[0])
            .Where(region => region.Circle.Covers(view) || (!wanted.Covers(view) && region.Circle.StandsInFor(wanted)))
            .OrderBy(region => region.FetchedAt is not null && !IsDue(region) ? 0 : region.Refresh is not null ? 1 : 2)
            .ThenByDescending(region => region.FetchedAt ?? 0)
            .FirstOrDefault();
        if (covering is not null) return covering;

        var added = new Region(wanted, feeds);
        _regions.Add(added);
        return added;
    }

    private bool IsDue(Region region, TimeSpan? after = null)
    {
        if (Pick(region) is not { } feed) return false;
        return region.FetchedAt is not { } fetchedAt || Now >= fetchedAt + (after ?? PaceOf(feed).Interval!.Value).TotalMilliseconds;
    }

    /// <summary>The first source for this place that works and has allowance left for polling.</summary>
    private Feed? Pick(Region region, ICollection<Feed>? except = null) =>
        region.Feeds.FirstOrDefault(feed => except?.Contains(feed) != true && !feed.Failing && PaceOf(feed).Interval is not null);

    private Pace PaceOf(Feed feed) => Pace.For(feed.Allowance, feed.IntervalMs is { } own ? _options with { IntervalMs = own } : _options);

    private async Task RefreshAsync(Region region, Refresh refresh)
    {
        try
        {
            List<Feed> tried = [];
            while (Pick(region, tried) is { } feed)
            {
                tried.Add(feed);
                try
                {
                    var seen = await AcrossBordersAsync(region, feed, await feed.AroundAsync(Fit(region.Circle, feed), refresh.Left.Token, refresh.Ahead));
                    var now = Now;
                    _store.Apply(seen, now);
                    (region.FetchedAt, region.Source) = (now, feed);
                    _logger.LogDebug("{Source} reported {Count} aircraft; {Remaining} requests left today", feed.Name, seen.Count, feed.Allowance.Remaining);
                    return;
                }
                catch (FeedException) { }
            }
        }
        catch (OperationCanceledException)
        {
            refresh.GivenUp = true;
        }
        finally
        {
            lock (_gate) region.Refresh = null;
        }
    }

    private static Circle Fit(Circle circle, Feed feed) => circle with { RadiusNm = Math.Min(circle.RadiusNm, feed.MaxRadiusNm) };

    /// <summary>
    /// Each place belongs to the first source that covers it. So what somebody further down the list says about the
    /// other side of a border is replaced by what the source over there says, and nobody is shown twice, or shown
    /// although that source left them out.
    /// </summary>
    private async Task<List<Aircraft>> AcrossBordersAsync(Region region, Feed feed, List<Aircraft> seen)
    {
        foreach (var neighbor in _feeds.TakeWhile(other => other != feed).Where(other => !region.Feeds.Contains(other) && !other.Failing))
        {
            try
            {
                var theirs = await neighbor.AroundAsync(Fit(region.Circle, neighbor), CancellationToken.None);
                seen = [.. seen.Where(aircraft => !neighbor.Covers(aircraft.Lat, aircraft.Lon)), .. theirs.Where(aircraft => neighbor.Covers(aircraft.Lat, aircraft.Lon))];
            }
            catch (FeedException) { }
        }
        return seen;
    }

    /// <summary>
    /// An aircraft missing from the newest answer has landed or left coverage, so it is not shown. Beyond the
    /// circle (a viewport too big for one), what other viewports brought in the last minute still counts.
    /// </summary>
    private bool IsCurrent(Region region, long? fetchedAt, Aircraft aircraft, long reportedAt)
    {
        if (IsParked(aircraft)) return false;
        if (fetchedAt is not { } since) return reportedAt >= Now - KeepRegion.TotalMilliseconds;
        return reportedAt >= since || (reportedAt >= since - 60_000 && !region.Circle.Contains(aircraft.Lat, aircraft.Lon));
    }

    /// <summary>The same for a view in pieces. Near the edge of one, an aircraft may have flown into the next since.</summary>
    private bool IsCurrent(List<(Circle Circle, long At)> fetched, Aircraft aircraft, long reportedAt)
    {
        var inside = false;
        foreach (var (circle, at) in fetched)
        {
            if (Math.Abs(circle.Lat - aircraft.Lat) * 60 > circle.RadiusNm || !(circle with { RadiusNm = circle.RadiusNm - Tiles.MarginNm }).Contains(aircraft.Lat, aircraft.Lon)) continue;
            if (reportedAt < at) return false;
            inside = true;
        }
        return inside || reportedAt >= Now - 60_000;
    }

    private static bool IsParked(Aircraft aircraft) => aircraft.OnGround && aircraft.Speed is null or 0;

    private FeedStatus Status(Region region)
    {
        var working = Pick(region);
        var feed = working ?? region.Source ?? region.Feeds[0];
        var allowance = feed.Allowance;
        var state = working is null
            ? region.Feeds.Any(candidate => candidate.Failing) ? "down" : "exhausted"
            : PaceOf(feed).Slowed ? "slowed" : "live";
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
        if (region.FetchedAt is null && region.Refresh is not null)
        {
            // Nothing to show yet, and it is on its way.
            wait = TimeSpan.FromSeconds(1);
        }
        else if (Pick(region) is { } feed)
        {
            var due = (region.FetchedAt ?? Now) + (long)PaceOf(feed).Interval!.Value.TotalMilliseconds;
            wait = TimeSpan.FromMilliseconds(due - Now);
        }
        else
        {
            var now = _clock.GetUtcNow();
            wait = region.Feeds.Min(candidate => candidate.Failing ? candidate.RetryAt : candidate.Allowance.ResetAt) - now;
            // A phone that was told to wait until midnight would miss a key being added, or a restart.
            if (wait > LongestWait) wait = LongestWait;
        }
        return Math.Max(500, (long)wait.TotalMilliseconds);
    }

    private sealed class Region(Circle circle, List<Feed> feeds)
    {
        public Circle Circle { get; } = circle;

        /// <summary>Those that know the middle of it, in order.</summary>
        public List<Feed> Feeds { get; } = feeds;
        public DateTimeOffset WantedAt { get; set; }
        public Refresh? Refresh { get; set; }
        public long? FetchedAt { get; set; }
        public Feed? Source { get; set; }
    }

    private sealed class Refresh
    {
        public Task Done { get; set; } = Task.CompletedTask;
        public int Waiting { get; set; }
        public bool Ahead { get; init; }
        public CancellationTokenSource Left { get; } = new();

        /// <summary>It never got to ask anybody, because everyone had left.</summary>
        public bool GivenUp { get; set; }
    }

    private sealed record Lookup(long At, Lazy<Task<bool>> Answer);
}
