using System.Diagnostics.Metrics;
using OpenTelemetry;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Swim;

/// <summary>
/// Reports how the service in <c>swim/</c> is doing along with our own numbers, so that it needs neither a collector's address
/// nor anything else that talks to the outside. Runs only when there is a collector.
/// </summary>
public sealed class SwimWatch : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly Meter _meter = new(Measures.Name);
    private readonly SwimClient _swim;
    private readonly TimeProvider _clock;
    private volatile SwimStatus? _status;

    public SwimWatch(SwimClient swim, TimeProvider clock)
    {
        (_swim, _clock) = (swim, clock);
        if (!swim.Enabled) return;

        IEnumerable<Measurement<T>> Each<T>(Func<SwimStatus, SwimFeed, T> part) where T : struct =>
            _status is not { } status ? [] : status.Feeds.Where(feed => feed.Value.Messages > 0).Select(feed => new Measurement<T>(part(status, feed.Value), new KeyValuePair<string, object?>("planetime.source", feed.Key)));
        IEnumerable<Measurement<long>> One(Func<SwimStatus, long> part) => _status is { } status ? [new(part(status))] : [];

        _meter.CreateObservableCounter("planetime.swim.messages", () => Each((_, feed) => feed.Messages), "{message}", "Messages from each SWIM feed.");
        _meter.CreateObservableCounter("planetime.swim.bytes", () => Each((_, feed) => feed.Bytes), "By", "What those messages weighed.");
        _meter.CreateObservableGauge("planetime.swim.age", () => Each((status, feed) => (status.Now - feed.LastAt) / 1000.0), "s", "Time since each SWIM feed last said something.");
        _meter.CreateObservableGauge("planetime.swim.aircraft", () => One(status => status.Aircraft), "{aircraft}", "Aircraft the SWIM service knows of.");
        _meter.CreateObservableCounter("planetime.swim.broken", () => One(status => status.Broken), "{message}", "Messages that could not be read to the end.");
    }

    protected override async Task ExecuteAsync(CancellationToken cancel)
    {
        if (!_swim.Enabled) return;
        using var timer = new PeriodicTimer(Every, _clock);
        do
        {
            // Looking at the clock twice a minute is not worth a trace.
            using (SuppressInstrumentationScope.Begin()) _status = await _swim.StatusAsync(cancel);
        }
        while (await timer.WaitForNextTickAsync(cancel));
    }

    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }
}
