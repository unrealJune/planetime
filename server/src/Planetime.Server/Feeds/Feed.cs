using System.Diagnostics;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Feeds;

public enum LookupKind { Callsign, Registration, Hex }

/// <summary>A source that could not answer. The message says why, and never holds its key or a position.</summary>
public sealed class FeedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One configured source: its requests, its allowance, and how long it is left alone after failing.</summary>
public sealed class Feed(FeedOptions options, IHttpClientFactory clients, AircraftTypes types, TimeProvider clock, ILogger logger)
{
    public const string ClientName = "feed";
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestBackoff = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(100);

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Quota _quota = new(options.RequestsPerDay, clock);
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;
    private int _failures;
    private long _retryAt;
    private int _hurried;

    public string Name => options.Name;
    public int MaxRadiusNm => options.MaxRadiusNm;
    public int? IntervalMs => options.IntervalMs;
    public bool CoversEverything => options.Coverage is null;
    /// <summary>It is our own, and can be asked any number of things at once.</summary>
    public bool Unhurried => options.MinIntervalMs == 0;
    public bool Covers(double lat, double lon) => options.Coverage?.Contains(lat, lon) ?? true;
    public Allowance Allowance => _quota.Current;
    public DateTimeOffset RetryAt => new(Interlocked.Read(ref _retryAt), TimeSpan.Zero);
    public bool Failing => clock.GetUtcNow() < RetryAt;

    public bool CanLookUp(LookupKind kind) => Template(kind) != "";

    /// <param name="circle">Where to look.</param>
    /// <param name="left">Gives up the place in the line. A request that has been sent goes on, because its answer is worth having.</param>
    /// <param name="ahead">Nobody is waiting for this, so whoever does goes first.</param>
    public Task<List<Aircraft>> AroundAsync(Circle circle, CancellationToken left, bool ahead = false) =>
        AskAsync(options.PointPath
            .Replace("{lat}", FormattableString.Invariant($"{circle.Lat:0.####}"))
            .Replace("{lon}", FormattableString.Invariant($"{circle.Lon:0.####}"))
            .Replace("{radius}", FormattableString.Invariant($"{circle.RadiusNm}")), "area", left, ahead);

    public Task<List<Aircraft>> LookUpAsync(LookupKind kind, string value, CancellationToken left)
    {
        var text = Uri.EscapeDataString(value);
        return AskAsync(Template(kind).Replace("{callsign}", text).Replace("{registration}", text).Replace("{hex}", text), kind.ToString().ToLowerInvariant(), left);
    }

    private string Template(LookupKind kind) => kind switch
    {
        LookupKind.Callsign => options.CallsignPath,
        LookupKind.Registration => options.RegistrationPath,
        _ => options.HexPath,
    };

    private async Task<List<Aircraft>> AskAsync(string path, string kind, CancellationToken left, bool ahead = false)
    {
        await (ahead ? WaitForAGapAsync(left) : WaitTurnAsync(left));
        _quota.Spend();
        // Of its own, because one request can answer many people: each of their spans only waits for it.
        using var span = Measures.Spans.StartActivity("feed.request");
        span?.SetTag("planetime.source", Name).SetTag("planetime.kind", kind);
        var outcome = "failed";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.BaseUrl.TrimEnd('/')}/{path}");
            if (options.ApiKey != "") request.Headers.TryAddWithoutValidation(options.ApiKeyHeader, options.ApiKey);
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);

            var refusedFor = _quota.Observe(response);
            if (!response.IsSuccessStatusCode)
            {
                if (refusedFor is { } wait) LeaveAlone(wait);
                outcome = "refused";
                throw new FeedException($"{Name} answered {(int)response.StatusCode}.");
            }

            await using var body = await response.Content.ReadAsStreamAsync(CancellationToken.None);
            var aircraft = await Readsb.ReadAsync(body, types, clock.GetUtcNow().ToUnixTimeMilliseconds(), CancellationToken.None);
            _failures = 0;
            outcome = "ok";
            span?.SetTag("planetime.count", aircraft.Count);
            return aircraft;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            BackOff();
            var reason = error as FeedException ?? new FeedException($"{Name} could not be read: {error.GetType().Name}.", error);
            logger.LogWarning("{Reason} Next try in {Seconds} s.", reason.Message, Math.Max(0, (int)(RetryAt - clock.GetUtcNow()).TotalSeconds));
            throw reason;
        }
        finally
        {
            span?.SetTag("planetime.outcome", outcome).SetStatus(outcome == "ok" ? ActivityStatusCode.Unset : ActivityStatusCode.Error);
            Measures.FeedRequest(Name, kind, outcome);
        }
    }

    /// <summary>One request at a time, no closer together than the source allows.</summary>
    private async Task WaitTurnAsync(CancellationToken cancel)
    {
        Interlocked.Increment(ref _hurried);
        try
        {
            await _turn.WaitAsync(cancel);
            try
            {
                if (UntilNext is { Ticks: > 0 } wait) await Task.Delay(wait, clock, cancel);
                _lastRequest = clock.GetUtcNow();
            }
            finally
            {
                _turn.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _hurried);
        }
    }

    /// <summary>Takes a turn only when it is free and nobody is waiting for one.</summary>
    private async Task WaitForAGapAsync(CancellationToken cancel)
    {
        while (true)
        {
            if (Volatile.Read(ref _hurried) == 0 && await _turn.WaitAsync(0, cancel))
            {
                try
                {
                    if (UntilNext <= TimeSpan.Zero)
                    {
                        _lastRequest = clock.GetUtcNow();
                        return;
                    }
                }
                finally
                {
                    _turn.Release();
                }
            }
            await Task.Delay(Gap, clock, cancel);
        }
    }

    private TimeSpan UntilNext => _lastRequest == DateTimeOffset.MinValue ? TimeSpan.Zero : _lastRequest.AddMilliseconds(options.MinIntervalMs) - clock.GetUtcNow();

    private void BackOff()
    {
        // A day that is spent is not a fault: it has its own end.
        if (Allowance is { Limit: not null, Remaining: 0 }) return;
        var wait = FirstBackoff * Math.Pow(2, Math.Min(_failures++, 10));
        LeaveAlone(wait < LongestBackoff ? wait : LongestBackoff);
    }

    private void LeaveAlone(TimeSpan wait)
    {
        var until = (clock.GetUtcNow() + wait).UtcTicks;
        if (until > Interlocked.Read(ref _retryAt)) Interlocked.Exchange(ref _retryAt, until);
    }
}
