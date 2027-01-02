using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Feeds;

/// <summary>The <c>feed</c> object of an answer.</summary>
public sealed record FeedStatus(string State, string Source, long? AgeMs, int? RemainingToday, int? LimitToday);

/// <summary>What is known about a viewport, and when asking again can bring something new.</summary>
public sealed record LiveView(FeedStatus Feed, long RefreshAfterMs, List<Aircraft> Aircraft);

/// <summary>
/// Turns people looking at the map into as few upstream requests as possible. A viewport inside a circle that was just
/// fetched costs nothing; everyone who wants the same circle waits for the same request; and a viewport that everyone has
/// left gives up its place in the line. What they see comes from the <see cref="AircraftStore"/>, so a place that hasn't
/// been fetched yet shows who should be there by now.
/// </summary>
public sealed partial class LiveFeed
{
    // Long enough for a slow answer, short enough that the phone gets the last known sky instead of a spinner.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan KeepRegion = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    internal const int WideRadiusNm = 250;
    /// <summary>At most this many from a source that has to be asked slowly. The rest of a larger view comes from memory.</summary>
    private const int MostTiles = 24;
    private const int AheadAtOnce = 5;
    /// <summary>
    /// A view is renewed after this for each of its pieces, which is every 30 s for a whole country: what its source allows,
    /// and some left over. Aircraft hardly move on such a map, and glide in between.
    /// </summary>
    private static readonly TimeSpan EachPiece = TimeSpan.FromSeconds(1.25);

    private readonly List<Feed> _feeds;
    private readonly AircraftStore _store;
    private readonly Borders _borders;
    private readonly Itineraries _itineraries;
    private readonly FeedsOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<LiveFeed> _logger;

    private readonly Lock _gate = new();
    private readonly List<Region> _regions = [];
    /// <summary>The net of tiles, as far as somebody has needed it: for each circle the regions that fill it.</summary>
    private readonly Dictionary<Circle, Region[]> _net = [];
    private int _underway;
    private long _lookedAt;

    public LiveFeed(IEnumerable<Feed> feeds, AircraftStore store, Borders borders, Itineraries itineraries, FeedsOptions options, TimeProvider clock, ILogger<LiveFeed> logger)
    {
        _feeds = [.. feeds];
        if (_feeds.Count == 0) throw new InvalidOperationException("Feeds:Sources has no enabled source.");
        (_store, _borders, _itineraries, _options, _clock, _logger) = (store, borders, itineraries, options, clock, logger);
    }

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>When somebody last looked at the sky, in Unix milliseconds. 0 for never.</summary>
    internal long LookedAt => Interlocked.Read(ref _lookedAt);

    /// <summary>A source that only allows so much in a day is asked for what people look at, and for nothing else.</summary>
    internal bool HasDailyLimit => _feeds.Any(feed => feed.Allowance.Limit is not null);

    /// <summary>Somebody else's source has refused or failed a moment ago.</summary>
    internal bool IsTroubled => _feeds.Any(feed => feed is { Unhurried: false, Failing: true });

    /// <summary>The sky in a viewport, refreshed first when it is time to.</summary>
    public Task<LiveView> LookAsync(Bbox view, CancellationToken cancel)
    {
        Interlocked.Exchange(ref _lookedAt, Now);
        return IsWide(view) ? LookWideAsync(view, cancel) : LookOnceAsync(view, Patience, cancel);
    }

    /// <summary>What is in memory about a viewport. Asks nobody, and leaves no wish behind that somebody should.</summary>
    public LiveView Recall(Bbox view)
    {
        Region region;
        lock (_gate)
        {
            region = IsWide(view) ? Middle(view, Pieces(Tiles.Over(view, WideRadiusNm)[0])) : Find(view, out var wanted) ?? wanted;
        }
        return new LiveView(Status(region), 0, _store.In(view));
    }

    /// <summary>
    /// A view that one request can't fill. It comes in pieces, the middle first and one with each answer, until all of it
    /// is there. What is remembered of the world doesn't count as that: it only fills the gaps until then. After that the
    /// pieces are renewed while nobody has to wait for them.
    /// </summary>
    private async Task<LiveView> LookWideAsync(Bbox view, CancellationToken cancel)
    {
        List<Region> regions = [];
        List<Refresh> awaited = [];
        bool filling;
        lock (_gate)
        {
            var now = Now;
            var slow = 0;
            foreach (var region in Tiles.Over(view, WideRadiusNm).SelectMany(Pieces))
            {
                region.WantedAt = now;
                if (region.Feeds[0].Unhurried || ++slow <= MostTiles) regions.Add(region);
            }

            foreach (var region in regions.Where(region => region.Refresh is null && Pick(region) is { Unhurried: true } && IsDue(region))) awaited.Add(Start(region));
            var hurried = regions.FindAll(region => Pick(region) is { Unhurried: false });
            var interval = EachPiece * Math.Min(slow, MostTiles);
            // Renewed in time, none gets twice as old as it should. Whatever is has been left alone for a while.
            var missing = hurried.FindAll(region => IsDue(region, interval, times: 2));
            filling = missing.Count > 1;
            if (missing is [var next, ..]) awaited.Add(next.Refresh ?? Start(next));
            var spare = AheadAtOnce - regions.Count(region => region.Refresh is { Ahead: true });
            foreach (var region in hurried.Except(missing).Where(region => region.Refresh is null && IsDue(region, interval)).OrderBy(region => region.FetchedAt).Take(spare)) Start(region, ahead: true);
            foreach (var refresh in awaited) refresh.Waiting++;
        }
        await Task.WhenAll(awaited.Select(refresh => WaitAsync(refresh, Patience, cancel)));

        var aircraft = _store.In(view);
        var middle = Middle(view, regions);
        var status = Status(middle);
        Measures.Shown(status, aircraft.Count);
        return new LiveView(status, filling ? 500 : Math.Max(RefreshAfter(middle), _options.FastIntervalMs), aircraft);
    }

    /// <summary>Of regions from the middle of a view outward, the one that the middle belongs to.</summary>
    private Region Middle(Bbox view, IReadOnlyList<Region> regions)
    {
        var first = Covering(view.CentreLat, view.CentreLon)[0];
        return regions.FirstOrDefault(region => region.Feeds[0] == first) ?? regions[0];
    }

    /// <summary>
    /// Whether one circle is not enough, or its source doesn't know all of the view. Never with a daily limit, which this
    /// would use up before noon.
    /// </summary>
    private bool IsWide(Bbox view)
    {
        if (HasDailyLimit) return false;
        var feeds = Covering(view.CentreLat, view.CentreLon);
        if (!Circle.For(view, feeds.Max(feed => feed.MaxRadiusNm)).Covers(view)) return true;
        return Spots(view, 3).Any(spot => Covering(spot.Lat, spot.Lon)[0] != feeds[0]);
    }

    /// <summary>The regions that fill a circle of the net together: one for each source that some of its square belongs to.</summary>
    internal Region[] Pieces(Circle tile)
    {
        lock (_gate)
        {
            if (_net.TryGetValue(tile, out var pieces)) return pieces;
            return _net[tile] = [.. Spots(Tiles.SquareOf(tile), 9)
                .Select(spot => Covering(spot.Lat, spot.Lon))
                .DistinctBy(feeds => feeds[0])
                .Select(feeds => new Region(tile, feeds, IndexOf(feeds[0])))
                .OrderBy(region => region.Lead)];
        }
    }

    /// <summary>Places spread evenly over a box, its corners included.</summary>
    private static IEnumerable<(double Lat, double Lon)> Spots(Bbox box, int aSide) =>
        from row in Enumerable.Range(0, aSide)
        from column in Enumerable.Range(0, aSide)
        select (box.South + (box.North - box.South) * row / (aSide - 1), Sphere.WrapLongitude(box.West + box.Width * column / (aSide - 1)));

    private int IndexOf(Feed feed) => _feeds.IndexOf(feed);

    /// <summary>Renews one piece of the net in a turn that nobody waits for, and only when nobody's own are still to come.</summary>
    /// <param name="pieces">Which ones it may be.</param>
    /// <param name="urgency">The most urgent one is taken, and none that has 0.</param>
    /// <param name="cancel">Stops waiting for it.</param>
    /// <returns>Null when this was not the moment, and false when nobody could answer.</returns>
    internal async Task<bool?> RenewAsync(IReadOnlyList<Region> pieces, Func<Region, double> urgency, CancellationToken cancel)
    {
        Refresh refresh;
        lock (_gate)
        {
            if (_underway > 0 || HasDailyLimit) return null;
            var (next, most) = pieces.Where(piece => piece.Refresh is null && Pick(piece) is not null).Select(piece => (piece, urgency(piece))).DefaultIfEmpty().MaxBy(pair => pair.Item2);
            if (most <= 0) return null;
            refresh = Start(next, ahead: true);
        }
        await refresh.Done.WaitAsync(cancel);
        return refresh.GivenUp ? null : !refresh.Failed;
    }

    private Refresh Start(Region region, bool ahead = false)
    {
        var refresh = region.Refresh = new Refresh { Ahead = ahead };
        if (ahead) _underway++;
        refresh.Done = Task.Run(() => RefreshAsync(region, refresh), CancellationToken.None);
        return refresh;
    }

    private async Task<LiveView> LookOnceAsync(Bbox view, TimeSpan patience, CancellationToken cancel)
    {
        Region region;
        Refresh? refresh;
        do
        {
            lock (_gate)
            {
                region = RegionFor(view);
                region.WantedAt = Now;
                // Their surroundings are where people go next.
                foreach (var piece in Tiles.Over(view, WideRadiusNm).SelectMany(Pieces)) piece.WantedAt = Now;
                refresh = region.Refresh ?? (IsDue(region) ? Start(region) : null);
                if (refresh is not null) refresh.Waiting++;
            }
            if (refresh is not null) await WaitAsync(refresh, patience, cancel);
        }
        // Everyone else left just before, and took its place in the line with them.
        while (refresh is { GivenUp: true });

        var aircraft = _store.In(view);
        var status = Status(region);
        Measures.Shown(status, aircraft.Count);
        return new LiveView(status, RefreshAfter(region), aircraft);
    }

    private async Task WaitAsync(Refresh refresh, TimeSpan patience, CancellationToken cancel)
    {
        try { await refresh.Done.WaitAsync(patience, cancel); }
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

    /// <summary>The sources that know a place. Where none does, the answer of any of them is as good.</summary>
    private List<Feed> Covering(double lat, double lon)
    {
        var covering = _feeds.Where(feed => feed.Covers(lat, lon)).ToList();
        return covering.Count > 0 ? covering : [.. _feeds];
    }

    /// <summary>The region for a viewport, made when there is none yet.</summary>
    private Region RegionFor(Bbox view)
    {
        var now = Now;
        _regions.RemoveAll(region => region.Refresh is null && now - region.WantedAt > KeepRegion.TotalMilliseconds);
        if (Find(view, out var wanted) is { } there) return there;
        _regions.Add(wanted);
        return wanted;
    }

    /// <summary>
    /// Of the circles that cover the viewport: a fresh one, else one being fetched, else the newest. The net's are larger than
    /// most, so they do only as long as they are fresh.
    /// </summary>
    private Region? Find(Bbox view, out Region wanted)
    {
        var feeds = Covering(view.CentreLat, view.CentreLon);
        var circle = Circle.For(view, feeds.Max(feed => feed.MaxRadiusNm));
        wanted = new Region(circle, feeds);
        return _regions
            .Concat(Tiles.Over(view, WideRadiusNm).SelectMany(Pieces).Where(piece => piece.FetchedAt is not null && !IsDue(piece)))
            // Across a border somebody else has to be asked, even inside a circle that reaches over it.
            .Where(region => region.Feeds[0] == feeds[0])
            .Where(region => region.Circle.Covers(view) || (!circle.Covers(view) && region.Circle.StandsInFor(circle)))
            .OrderBy(region => region.FetchedAt is not null && !IsDue(region) ? 0 : region.Refresh is not null ? 1 : 2)
            .ThenByDescending(region => region.FetchedAt ?? 0)
            .FirstOrDefault();
    }

    private bool IsDue(Region region, TimeSpan? after = null, int times = 1)
    {
        if (Pick(region) is not { } feed) return false;
        var pace = PaceOf(feed).Interval!.Value;
        return region.FetchedAt is not { } fetchedAt || Now >= fetchedAt + (after > pace ? after.Value : pace).TotalMilliseconds * times;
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
                    var circle = Fit(region.Circle, feed);
                    var rank = IndexOf(feed);
                    // It may stand in for those before it, and whoever comes after it knows better about their own places.
                    bool SpeaksFor(double lat, double lon) => _borders.Of(lat, lon) is var owner && (owner == Borders.Nobody || (owner >= region.Lead && owner <= rank));
                    var seen = (await feed.AroundAsync(circle, refresh.Left.Token, refresh.Ahead)).FindAll(aircraft => SpeaksFor(aircraft.Lat, aircraft.Lon));
                    var answers = region.Lead > 0 ? [(feed, seen)] : await AcrossBordersAsync(region, feed, seen);
                    var now = Now;
                    foreach (var (from, theirs) in answers) _store.Apply(theirs, now, IndexOf(from));
                    _store.Miss(circle, now, SpeaksFor);
                    (region.FetchedAt, region.Source, region.Count) = (now, feed, answers[0].Seen.Count);
                    foreach (var (_, theirs) in answers) _itineraries.Want(theirs, lookedAt: false);
                    _logger.LogDebug("{Source} reported {Count} aircraft; {Remaining} requests left today", feed.Name, seen.Count, feed.Allowance.Remaining);
                    return;
                }
                catch (FeedException) { }
            }
            refresh.Failed = true;
        }
        catch (OperationCanceledException)
        {
            refresh.GivenUp = true;
        }
        finally
        {
            lock (_gate)
            {
                region.Refresh = null;
                if (refresh.Ahead) _underway--;
            }
        }
    }

    private static Circle Fit(Circle circle, Feed feed) => circle with { RadiusNm = Math.Min(circle.RadiusNm, feed.MaxRadiusNm) };

    /// <summary>
    /// Each place belongs to the first source that covers it. So what somebody further down the list says about the
    /// other side of a border is replaced by what the source over there says, and nobody is shown twice, or shown
    /// although that source left them out. The answer of the one who was asked comes first.
    /// </summary>
    private async Task<List<(Feed From, List<Aircraft> Seen)>> AcrossBordersAsync(Region region, Feed feed, List<Aircraft> seen)
    {
        List<(Feed, List<Aircraft>)> others = [];
        foreach (var neighbor in _feeds.TakeWhile(other => other != feed).Where(other => !region.Feeds.Contains(other) && !other.Failing))
        {
            try
            {
                var theirs = await neighbor.AroundAsync(Fit(region.Circle, neighbor), CancellationToken.None);
                others.Add((neighbor, theirs.FindAll(aircraft => neighbor.Covers(aircraft.Lat, aircraft.Lon))));
                seen = seen.FindAll(aircraft => !neighbor.Covers(aircraft.Lat, aircraft.Lon));
            }
            catch (FeedException) { }
        }
        return [(feed, seen), .. others];
    }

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
}
