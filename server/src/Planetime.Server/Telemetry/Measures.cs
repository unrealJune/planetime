using System.Diagnostics;
using System.Diagnostics.Metrics;
using Planetime.Server.Aero;
using Planetime.Server.Feeds;

namespace Planetime.Server.Telemetry;

/// <summary>
/// What this server counts about itself. Every value is a number or one of the words written here or in
/// configuration, never something a person asked for. Without a collector nobody listens and these do nothing.
/// </summary>
public static class Measures
{
    public const string Name = "Planetime.Server";

    public static readonly ActivitySource Spans = new(Name);

    private static readonly Meter Meter = new(Name);
    private static readonly Counter<long> FeedRequests = Meter.CreateCounter<long>("planetime.feed.requests", "{request}", "Requests for positions.");
    private static readonly Histogram<double> FeedAge = Meter.CreateHistogram<double>("planetime.feed.age", "s", "Age of the sky somebody was shown.",
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [1, 2, 5, 8, 12, 20, 35, 60, 120, 300, 900, 3600] });
    private static readonly Counter<long> AeroRequests = Meter.CreateCounter<long>("planetime.aeroapi.requests", "{request}", "AeroAPI requests, and those that were not sent.");
    private static readonly Counter<long> CacheLookups = Meter.CreateCounter<long>("planetime.cache.lookups", "{lookup}", "Answers that were already here, and those that were not.");
    private static readonly Counter<long> Relayed = Meter.CreateCounter<long>("planetime.telemetry.relayed", "{request}", "The apps' telemetry passed on to the collector.");

    /// <param name="source">The source's configured name.</param>
    /// <param name="kind"><c>area</c>, <c>callsign</c>, <c>registration</c> or <c>hex</c>.</param>
    /// <param name="outcome"><c>ok</c>, <c>refused</c> (it said no) or <c>failed</c>.</param>
    public static void FeedRequest(string source, string kind, string outcome) =>
        FeedRequests.Add(1, new("planetime.source", source), new("planetime.kind", kind), new("planetime.outcome", outcome));

    public static void Shown(FeedStatus feed, int aircraft)
    {
        if (feed.AgeMs is { } age) FeedAge.Record(age / 1000.0, new KeyValuePair<string, object?>("planetime.state", feed.State));
        Activity.Current?.SetTag("planetime.state", feed.State).SetTag("planetime.age_ms", feed.AgeMs).SetTag("planetime.count", aircraft);
    }

    /// <param name="kind"><c>flight</c> or <c>track</c>.</param>
    /// <param name="outcome"><c>ok</c>, <c>refused</c>, <c>failed</c>, or why it was not sent: <c>budget</c>, <c>pace</c>, <c>ledger</c>.</param>
    public static void AeroRequest(string kind, string outcome) => AeroRequests.Add(1, new("planetime.kind", kind), new("planetime.outcome", outcome));

    public static void Cache(string cache, bool hit) => CacheLookups.Add(1, new("planetime.cache", cache), new("planetime.result", hit ? "hit" : "miss"));

    public static void Relay(string signal, string outcome) => Relayed.Add(1, new("planetime.signal", signal), new("planetime.outcome", outcome));
}

/// <summary>Numbers that are looked up when a report is due. Made only when there is a collector to report to.</summary>
public sealed class Gauges : IHostedService, IDisposable
{
    private readonly Meter _meter = new(Measures.Name);

    public Gauges(IEnumerable<Feed> feeds, AeroOptions aero, AeroLedger ledger)
    {
        List<Feed> limited = [.. feeds];
        IEnumerable<Measurement<int>> Of(Func<Allowance, int> part) => limited
            .Select(feed => (feed.Name, feed.Allowance))
            .Where(feed => feed.Allowance.Limit is not null)
            .Select(feed => new Measurement<int>(part(feed.Allowance), new KeyValuePair<string, object?>("planetime.source", feed.Name)));
        _meter.CreateObservableGauge("planetime.feed.allowance", () => Of(allowance => allowance.Remaining), "{request}", "Requests left of the source's day.");
        _meter.CreateObservableGauge("planetime.feed.allowance.limit", () => Of(allowance => allowance.Limit!.Value), "{request}", "Requests in the source's day.");

        if (!aero.Enabled) return;
        _meter.CreateObservableGauge("planetime.aeroapi.spend", () => (double)ledger.SpentUsd, "{USD}", "Spent on AeroAPI this calendar month.");
        _meter.CreateObservableGauge("planetime.aeroapi.budget", () => (double)aero.MonthlyBudgetUsd, "{USD}", "Where spending on AeroAPI stops each month.");
    }

    public Task StartAsync(CancellationToken cancel) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancel) => Task.CompletedTask;
    public void Dispose() => _meter.Dispose();
}
