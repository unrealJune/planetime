using System.Collections.Concurrent;
using System.Diagnostics;
using Planetime.Server.Geo;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Feeds;

// Questions about one aircraft: one that somebody searches for, and one that somebody has opened.
public sealed partial class LiveFeed
{
    private static readonly TimeSpan RememberMiss = TimeSpan.FromMinutes(2);
    /// <summary>The sheet of an aircraft is open already, and shows an estimate until the report is here.</summary>
    private static readonly TimeSpan SheetPatience = TimeSpan.FromSeconds(3);
    /// <summary>A source that doesn't see an aircraft now will hardly see it a second later. Far out at sea it takes hours.</summary>
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<(LookupKind, string), Lookup> _lookups = new();
    private readonly Dictionary<string, Search> _searches = [];

    /// <summary>
    /// The newest about an aircraft that somebody has opened. A report that is due is renewed with its surroundings, which the
    /// map asks for anyway. An estimate may be off by more than those, so its aircraft is asked for by its address. Either
    /// goes before everything that is only renewed.
    /// </summary>
    public async Task<LiveView> FollowAsync(Sighting aircraft, CancellationToken cancel)
    {
        Interlocked.Exchange(ref _lookedAt, Now);
        var began = Stopwatch.GetTimestamp();
        var shown = aircraft.Now ?? aircraft.Aircraft;
        var view = Bbox.Around(shown.Lat, shown.Lon);
        LiveView? around = null;
        if (shown.EstimatedSince is null)
        {
            around = await LookOnceAsync(view, SheetPatience, cancel);
            // At the edge of a circle that was just fetched it can have flown out of it.
            if (Stopwatch.GetElapsedTime(began) >= SheetPatience || !IsBehind(shown.Hex)) return around;
        }

        var left = SheetPatience - Stopwatch.GetElapsedTime(began);
        var outcome = await SeekAsync(shown.Hex, left > TimeSpan.Zero ? left : TimeSpan.Zero, cancel);
        if (outcome is Sought.NobodyToAsk) return around ?? await LookOnceAsync(view, SheetPatience, cancel);
        var known = Recall(view);
        var status = outcome is Sought.Found ? known.Feed with { AgeMs = 0 } : known.Feed;
        Measures.Shown(status, known.Aircraft.Count);
        return known with { Feed = status, RefreshAfterMs = outcome is Sought.OnItsWay ? 1000 : Math.Max(_options.FastIntervalMs, (long)(PaceAt(shown)?.TotalMilliseconds ?? 0)) };
    }

    private bool IsBehind(string hex) => _store.Find(hex) is { Now: { } shown } seen && PaceAt(shown) is { } pace && Now - seen.ReportedAt >= pace.TotalMilliseconds;

    /// <summary>How often a place may be asked about. Null when nobody can be asked.</summary>
    private TimeSpan? PaceAt(Aircraft aircraft) =>
        Covering(aircraft.Lat, aircraft.Lon).Where(feed => !feed.Failing).Select(feed => PaceOf(feed).Interval).FirstOrDefault(interval => interval is not null);

    private enum Sought { Found, NotThere, OnItsWay, NobodyToAsk }

    /// <summary>Asks for an aircraft by its address, once for everyone who has it open, and not again right after nobody knew it.</summary>
    private async Task<Sought> SeekAsync(string hex, TimeSpan patience, CancellationToken cancel)
    {
        Search? search;
        do
        {
            lock (_gate)
            {
                foreach (var (old, done) in _searches)
                {
                    if (done.UnknownAt is { } at && Now - at >= AskAgainAfter.TotalMilliseconds) _searches.Remove(old);
                }
                if (!_searches.TryGetValue(hex, out search))
                {
                    if (!_feeds.Any(feed => CanAsk(feed, LookupKind.Hex) && PaceOf(feed).Interval is not null)) return Sought.NobodyToAsk;
                    var mine = _searches[hex] = search = new Search();
                    mine.Done = Task.Run(() => SeekAsync(hex, mine), CancellationToken.None);
                }
                if (search.UnknownAt is not null) return Sought.NotThere;
                search.Waiting++;
            }
            await WaitAsync(search, patience, cancel);
        }
        // Everyone else closed it just before, and took its place in the line with them.
        while (search.GivenUp);
        return !search.Done.IsCompleted ? Sought.OnItsWay : search.Failed ? Sought.NobodyToAsk : search.UnknownAt is null ? Sought.Found : Sought.NotThere;
    }

    private async Task SeekAsync(string hex, Search search)
    {
        int? found = null;
        try
        {
            found = await AskAsync(LookupKind.Hex, hex, search.Left.Token);
            search.Failed = found is null;
        }
        catch (OperationCanceledException)
        {
            search.GivenUp = true;
        }
        finally
        {
            lock (_gate)
            {
                if (found == 0) search.UnknownAt = Now;
                else _searches.Remove(hex);
            }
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

        var lookup = _lookups.GetOrAdd((kind, value), key => new Lookup(Now, new Lazy<Task<bool>>(() => Task.Run(async () =>
        {
            if (await AskAsync(key.Item1, key.Item2, CancellationToken.None) is not null) return true;
            // Nobody answered, so the next person to ask should get a fresh try.
            _lookups.TryRemove(key, out _);
            return false;
        }))));
        try { return await lookup.Answer.Value.WaitAsync(Patience, cancel); }
        catch (TimeoutException) { return false; }
    }

    private static bool CanAnswer(Feed feed) => !feed.Failing && feed.Allowance is not { Limit: not null, Remaining: <= 0 };

    private static bool CanAsk(Feed feed, LookupKind kind) => feed.CanLookUp(kind) && CanAnswer(feed);

    /// <summary>How many were found, or null when nobody answered.</summary>
    private async Task<int?> AskAsync(LookupKind kind, string value, CancellationToken left)
    {
        var answered = false;
        List<Feed> silent = [];
        foreach (var feed in _feeds)
        {
            if (!CanAsk(feed, kind))
            {
                if (CanAnswer(feed)) silent.Add(feed);
                continue;
            }
            try
            {
                var found = await feed.LookUpAsync(kind, value, left);
                answered = true;
                // Whoever covers a place and did not know this aircraft there may have left it out on purpose.
                foreach (var hidden in found.FindAll(aircraft => silent.Exists(first => first.Covers(aircraft.Lat, aircraft.Lon))))
                {
                    found.Remove(hidden);
                    // Nor is it where it was guessed to be.
                    if (kind is LookupKind.Hex) _store.Lose(hidden.Hex);
                }
                _store.Apply(found, Now, IndexOf(feed));
                if (found.Count > 0) return found.Count;
                if (feed.CoversEverything) return 0;
                silent.Add(feed);
            }
            catch (FeedException) { }
        }
        return answered ? 0 : null;
    }

    private sealed class Search : Refresh
    {
        /// <summary>When everybody who was asked said that they don't see it.</summary>
        public long? UnknownAt { get; set; }
    }

    private sealed record Lookup(long At, Lazy<Task<bool>> Answer);
}
