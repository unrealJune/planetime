using System.Globalization;
using System.Net;

namespace Planetime.Server.Feeds;

/// <summary>What is left of a source's day. <see cref="Limit"/> is null for a source without a daily limit.</summary>
public readonly record struct Allowance(int? Limit, int Remaining, DateTimeOffset ResetAt);

/// <summary>
/// Follows a source's daily allowance. Its own <c>x-ratelimit-*</c> headers are the truth, because other
/// programs behind the same address spend from it too; counting here only fills in until they arrive.
/// </summary>
public sealed class Quota
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private int? _limit;
    private int _remaining;
    private DateTimeOffset _resetAt = DateTimeOffset.MinValue;

    /// <param name="requestsPerDay">The limit until the source states one; 0 for none.</param>
    /// <param name="clock">Tells when the day is over.</param>
    public Quota(int requestsPerDay, TimeProvider clock)
    {
        (_clock, _limit, _remaining) = (clock, requestsPerDay > 0 ? requestsPerDay : null, requestsPerDay);
    }

    public Allowance Current
    {
        get
        {
            lock (_gate)
            {
                StartNewDayWhenDue();
                return new Allowance(_limit, _remaining, _resetAt);
            }
        }
    }

    /// <summary>Called before each request, so that parallel ones cannot overspend together.</summary>
    public void Spend()
    {
        lock (_gate)
        {
            StartNewDayWhenDue();
            if (_limit is not null) _remaining = Math.Max(0, _remaining - 1);
        }
    }

    /// <summary>
    /// Takes over what the response says. Returns how long to leave the source alone when it refused for a reason
    /// other than the day being spent, such as too many requests in one second.
    /// </summary>
    public TimeSpan? Observe(HttpResponseMessage response)
    {
        var limit = Number(response, "x-ratelimit-limit");
        var remaining = Number(response, "x-ratelimit-remaining");
        var reset = Number(response, "x-ratelimit-reset");
        var refused = response.StatusCode == HttpStatusCode.TooManyRequests;
        var retryAfter = RetryAfter(response);

        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (limit is > 0) _limit = limit;
            if (_limit is not null && remaining is not null) _remaining = remaining.Value;
            if (reset is not null) _resetAt = now.AddSeconds(reset.Value);
            if (!refused) return null;

            var spent = remaining == 0 || (remaining is null && retryAfter >= TimeSpan.FromMinutes(10));
            if (!spent) return retryAfter ?? TimeSpan.FromMinutes(1);

            _limit ??= 1;
            _remaining = 0;
            if (reset is null) _resetAt = now + (retryAfter ?? TimeSpan.FromHours(1));
            return null;
        }
    }

    private void StartNewDayWhenDue()
    {
        var now = _clock.GetUtcNow();
        if (now < _resetAt) return;
        // No limit means there is nothing to count; the window still moves so this stays cheap.
        if (_limit is not null) _remaining = _limit.Value;
        _resetAt = now + Day;
    }

    /// <summary>The first number in a header. Envoy writes the limit as <c>500, 500;w=86400</c>.</summary>
    private static int? Number(HttpResponseMessage response, string header)
    {
        if (!response.Headers.TryGetValues(header, out var values)) return null;
        var first = values.First().Split(',', ';')[0].Trim();
        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= 0 and < int.MaxValue ? (int)Math.Ceiling(number) : null;
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - _clock.GetUtcNow() is { Ticks: > 0 } wait ? wait : TimeSpan.Zero,
        _ => null,
    };
}
