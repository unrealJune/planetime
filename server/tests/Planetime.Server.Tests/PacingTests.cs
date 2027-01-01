using System.Net;
using Planetime.Server.Feeds;

namespace Planetime.Server.Tests;

public sealed class PacingTests
{
    private static Pace At(int remaining, int? limit = 500) => Pace.For(new Allowance(limit, remaining, default), new FeedsOptions());

    [Theory]
    [InlineData(500, 8, false)]
    [InlineData(251, 8, false)]
    [InlineData(250, 12, true)]
    [InlineData(125, 12, true)]
    [InlineData(124, 32, true)]
    [InlineData(50, 32, true)]
    [InlineData(49, 120, true)]
    [InlineData(26, 120, true)]
    public void It_slows_down_in_steps_as_the_day_runs_out(int remaining, double seconds, bool slowed)
    {
        Assert.Equal(new Pace(TimeSpan.FromSeconds(seconds), slowed), At(remaining));
    }

    [Theory]
    [InlineData(25)]
    [InlineData(1)]
    [InlineData(0)]
    public void The_last_twentieth_is_kept_for_searches(int remaining) => Assert.Null(At(remaining).Interval);

    [Fact]
    public void A_feeder_key_is_faster_and_a_source_without_a_limit_never_slows()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), At(7000, 7200).Interval);
        Assert.Equal(TimeSpan.FromSeconds(8), At(900, 1000).Interval);
        Assert.Equal(new Pace(TimeSpan.FromSeconds(8), false), At(0, null));
    }
}

public sealed class QuotaTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void The_sources_own_headers_win_over_counting()
    {
        var quota = new Quota(500, _clock);
        quota.Spend();
        Assert.Equal(499, quota.Current.Remaining);

        // Someone else behind the same address has been busy.
        Assert.Null(quota.Observe(Sky.Answer(_clock.Ms, remaining: 120)));
        Assert.Equal(new Allowance(500, 120, _clock.Now.AddSeconds(18419)), quota.Current);

        quota.Observe(Sky.Answer(_clock.Ms, remaining: 7000, limit: 7200));
        Assert.Equal(7200, quota.Current.Limit);
    }

    [Fact]
    public void A_new_day_starts_when_the_source_says()
    {
        var quota = new Quota(500, _clock);
        quota.Observe(Sky.Answer(_clock.Ms, remaining: 3));
        _clock.Pass(18418);
        Assert.Equal(3, quota.Current.Remaining);
        _clock.Pass(2);
        Assert.Equal(500, quota.Current.Remaining);
    }

    [Fact]
    public void A_429_ends_the_day_unless_it_is_only_about_this_second()
    {
        var quota = new Quota(500, _clock);
        var burst = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        burst.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(2), quota.Observe(burst));
        Assert.Equal(500, quota.Current.Remaining);

        var spent = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        spent.Headers.RetryAfter = new(TimeSpan.FromHours(3));
        Assert.Null(quota.Observe(spent));
        Assert.Equal(new Allowance(500, 0, _clock.Now.AddHours(3)), quota.Current);
    }
}
