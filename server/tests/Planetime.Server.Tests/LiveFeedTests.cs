using System.Globalization;
using System.Net;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;

namespace Planetime.Server.Tests;

public sealed class LiveFeedTests
{
    private static readonly Bbox Cincinnati = new(-84.9, 38.9, -84.4, 39.3);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static FeedRig Rig(int remaining = 400, params string[] aircraft)
    {
        var rig = new FeedRig();
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, remaining, 500, aircraft.Length == 0 ? [Sky.Delta2824] : aircraft);
        return rig;
    }

    [Fact]
    public async Task Twenty_people_looking_at_once_are_one_request()
    {
        var rig = Rig();
        rig.Net.Hold = new TaskCompletionSource();
        var looks = Enumerable.Range(0, 20)
            // Each sees a slightly different part of town.
            .Select(i => rig.Feed.LookAsync(Cincinnati with { West = -84.9 - i * 0.002, East = -84.4 - i * 0.002 }, Cancel)).ToList();
        await Task.Delay(50, Cancel);
        rig.Net.Hold.SetResult();

        var views = await Task.WhenAll(looks);
        Assert.Single(rig.Net.Asked);
        Assert.All(views, view => Assert.Equal("a44cfd", Assert.Single(view.Aircraft).Hex));
        Assert.All(views, view => Assert.Equal(new FeedStatus("live", "adsb.fi", 0, 400, 500), view.Feed));
        Assert.All(views, view => Assert.Equal(8000, view.RefreshAfterMs));
    }

    [Fact]
    public async Task A_caller_who_leaves_does_not_take_the_request_with_them()
    {
        var rig = Rig();
        rig.Net.Hold = new TaskCompletionSource();
        using var leaving = new CancellationTokenSource();
        var first = rig.Feed.LookAsync(Cincinnati, leaving.Token);
        var second = rig.Feed.LookAsync(Cincinnati, Cancel);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        rig.Net.Hold.SetResult();
        Assert.Single((await second).Aircraft);
        Assert.Single(rig.Net.Asked);
    }

    [Fact]
    public async Task Places_passed_on_the_way_do_not_hold_up_the_one_people_stop_at()
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi") with { MinIntervalMs = 300 });
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, 400, 500, Sky.Delta2824);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        foreach (var step in Enumerable.Range(1, 10))
        {
            using var moving = new CancellationTokenSource();
            var passed = rig.Feed.LookAsync(Cincinnati with { South = 38.7 - step * 3, North = 39.6 - step * 3 }, moving.Token);
            await moving.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => passed);
        }
        // Somebody else comes to the last of those places just as the first one leaves it.
        Assert.NotNull((await rig.Feed.LookAsync(Cincinnati with { South = 8.7, North = 9.6 }, Cancel)).Feed.AgeMs);
        Assert.Equal(2, rig.Net.Asked.Count);
        Assert.Contains("/point/9.", rig.Net.Urls[1]);
    }

    private static readonly Bbox India = new(68, 6, 97, 36);

    [Fact]
    public async Task A_whole_country_fills_from_the_middle_one_piece_with_each_answer()
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi", requestsPerDay: 0) with { MinIntervalMs = 20 });
        // An aircraft in the middle of whatever is asked for.
        rig.Net.Answer = request =>
        {
            var at = request.RequestUri!.Segments;
            return Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Plane($"{rig.Net.Asked.Count:x6}", double.Parse(at[^3].Trim('/'), CultureInfo.InvariantCulture), double.Parse(at[^2].Trim('/'), CultureInfo.InvariantCulture))]);
        };
        var view = await rig.Feed.LookAsync(India, Cancel);
        Assert.Single(rig.Net.Asked);
        Assert.Equal(500, view.RefreshAfterMs);

        var looks = 1;
        while (view.RefreshAfterMs == 500)
        {
            rig.Clock.Pass(1);
            view = await rig.Feed.LookAsync(India, Cancel);
            Assert.Equal(++looks, rig.Net.Asked.Count);
        }
        Assert.Equal(24, looks);
        Assert.InRange(view.Aircraft.Count, 18, 24);
        Assert.Equal(5000, view.RefreshAfterMs);

        // All of it is there, so nothing is asked until the oldest piece is half a minute old, and nobody waits for it.
        await rig.Feed.LookAsync(India, Cancel);
        Assert.Equal(24, rig.Net.Asked.Count);
        rig.Clock.Pass(20);
        await rig.Feed.LookAsync(India, Cancel);
        // Five at a time, so that a view that moves on leaves little behind.
        for (var i = 0; i < 50 && rig.Net.Asked.Count < 29; i++)
        {
            await Task.Delay(50, Cancel);
            rig.Clock.Pass(0.1);
        }
        await Task.Delay(200, Cancel);
        Assert.Equal(29, rig.Net.Asked.Count);
        // The oldest five. They set out together, so which of them goes first is chance.
        Assert.Equal(rig.Net.Urls.Take(5).Order(), rig.Net.Urls.Skip(24).Order());
    }

    [Fact]
    public async Task A_daily_limit_is_not_spent_on_whole_countries()
    {
        var rig = Rig();
        await rig.Feed.LookAsync(India, Cancel);
        Assert.Equal(8000, (await rig.Feed.LookAsync(India, Cancel)).RefreshAfterMs);
        Assert.Single(rig.Net.Asked);
    }

    [Fact]
    public async Task Who_waits_goes_before_what_is_only_renewed()
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi", requestsPerDay: 0) with { MinIntervalMs = 200 });
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Delta2824]);
        var small = India with { North = 22, East = 82 };
        while ((await rig.Feed.LookAsync(small, Cancel)).RefreshAfterMs == 500) rig.Clock.Pass(1);
        var filled = rig.Net.Asked.Count;
        rig.Clock.Pass(40);
        await rig.Feed.LookAsync(small, Cancel);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.InRange(rig.Net.Urls.ToList().FindIndex(url => url.Contains("/point/39.", StringComparison.Ordinal)), filled, filled + 1);
    }

    [Fact]
    public async Task Nothing_is_asked_while_nobody_looks_and_nothing_again_before_it_is_due()
    {
        var rig = Rig();
        Assert.Empty(rig.Net.Asked);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        rig.Clock.Pass(5);
        var again = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Single(rig.Net.Asked);
        Assert.Equal(5000, again.Feed.AgeMs);
        Assert.Equal(3000, again.RefreshAfterMs);

        rig.Clock.Pass(3);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(2, rig.Net.Asked.Count);
        // An hour with nobody there.
        rig.Clock.Pass(3600);
        Assert.Equal(2, rig.Net.Asked.Count);
    }

    [Fact]
    public async Task Zooming_into_a_fresh_circle_is_free_and_another_city_is_not()
    {
        var rig = Rig();
        await rig.Feed.LookAsync(new Bbox(-87, 37.5, -82, 40.5), Cancel);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        await rig.Feed.LookAsync(Bbox.Around(39.22, -84.6), Cancel);
        Assert.Single(rig.Net.Asked);
        await rig.Feed.LookAsync(new Bbox(-0.6, 51.3, -0.2, 51.6), Cancel);
        Assert.Equal(2, rig.Net.Asked.Count);
        Assert.EndsWith("/50", rig.Net.Urls[1]);
    }

    [Fact]
    public async Task Less_allowance_means_a_longer_wait_and_a_state_that_says_so()
    {
        var rig = Rig(remaining: 100);
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(("slowed", 32_000L, 100), (view.Feed.State, view.RefreshAfterMs, view.Feed.RemainingToday));
    }

    [Fact]
    public async Task When_the_day_is_spent_the_old_sky_stays_and_nothing_more_is_asked()
    {
        var rig = Rig(remaining: 25, Sky.Plane("aaaaaa", 39.1, -84.8, speed: 160));
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        rig.Clock.Pass(300);
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Single(rig.Net.Asked);
        Assert.Equal(new FeedStatus("exhausted", "adsb.fi", 300_000, 25, 500), view.Feed);
        // Five minutes further on by now.
        Assert.Equal(rig.Clock.Ms - 300_000, Assert.Single(view.Aircraft).EstimatedSince);
        Assert.Equal(600_000, view.RefreshAfterMs);

        // The reserve is there for someone looking for a particular flight.
        Assert.True(await rig.Feed.LookUpAsync(LookupKind.Callsign, "UAL1", Cancel));
        Assert.Equal(2, rig.Net.Asked.Count);

        // That search moved the reset: the source counts it from its latest answer.
        rig.Clock.Pass(18_420);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, 499, 500, Sky.Delta2824);
        Assert.Equal("live", (await rig.Feed.LookAsync(Cincinnati, Cancel)).Feed.State);
    }

    [Fact]
    public async Task A_429_for_the_day_is_exhausted_and_not_a_fault()
    {
        var rig = new FeedRig();
        rig.Net.Answer = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromHours(5));
            return response;
        };
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(new FeedStatus("exhausted", "adsb.fi", null, 0, 500), view.Feed);
        rig.Clock.Pass(3600);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Single(rig.Net.Asked);
    }

    [Fact]
    public async Task While_the_source_is_down_the_last_good_sky_is_served_and_tries_get_rarer()
    {
        var rig = Rig();
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        rig.Net.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        rig.Clock.Pass(10);
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(("down", 10_000L), (view.Feed.State, view.Feed.AgeMs));
        Assert.Single(view.Aircraft);
        Assert.Equal(5000, view.RefreshAfterMs);

        List<int> triedAt = [];
        for (var second = 1; second <= 120; second++)
        {
            rig.Clock.Pass(1);
            var before = rig.Net.Asked.Count;
            await rig.Feed.LookAsync(Cincinnati, Cancel);
            if (rig.Net.Asked.Count > before) triedAt.Add(second);
        }
        Assert.Equal([5, 15, 35, 75], triedAt);

        rig.Clock.Pass(300);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, 300, 500, Sky.Delta2824);
        Assert.Equal("live", (await rig.Feed.LookAsync(Cincinnati, Cancel)).Feed.State);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"ac":"no"}""")]
    public async Task Nonsense_from_the_source_counts_as_down(string body)
    {
        var rig = new FeedRig();
        rig.Net.Answer = _ => FakeNet.Json(body);
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal("down", view.Feed.State);
        Assert.Null(view.Feed.AgeMs);
        Assert.Empty(view.Aircraft);
    }

    [Fact]
    public async Task The_next_source_steps_in_when_the_first_fails()
    {
        var rig = new FeedRig(FeedRig.Source("first"), FeedRig.Source("second", requestsPerDay: 0));
        rig.Net.Answer = request => request.RequestUri!.Host == "first.example.com" ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Sky.Answer(rig.Clock.Ms, aircraft: Sky.Delta2824);
        var view = await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(new FeedStatus("live", "second", 0, null, null), view.Feed);
        Assert.Single(view.Aircraft);
    }

    [Fact]
    public async Task An_aircraft_that_is_no_longer_reported_disappears()
    {
        var rig = Rig(400, Sky.Plane("aaaaaa", 39, -84.6), Sky.Plane("bbbbbb", 39.1, -84.6));
        Assert.Equal(2, (await rig.Feed.LookAsync(Cincinnati, Cancel)).Aircraft.Count);
        rig.Clock.Pass(8);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, 400, 500, Sky.Plane("bbbbbb", 39.1, -84.5));
        Assert.Equal("bbbbbb", Assert.Single((await rig.Feed.LookAsync(Cincinnati, Cancel)).Aircraft).Hex);
    }

    [Fact]
    public async Task Parked_aircraft_are_left_out_and_taxiing_ones_are_not()
    {
        var rig = Rig(400, Sky.Plane("aaaaaa", 39.05, -84.66, altitude: "ground", speed: 0), Sky.Plane("bbbbbb", 39.05, -84.66, altitude: "ground", speed: 12));
        var taxiing = Assert.Single((await rig.Feed.LookAsync(Cincinnati, Cancel)).Aircraft);
        Assert.Equal(("bbbbbb", true, (int?)null), (taxiing.Hex, taxiing.OnGround, taxiing.Altitude));
    }

    [Fact]
    public async Task The_same_search_by_many_people_is_one_request()
    {
        var rig = Rig();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => rig.Feed.LookUpAsync(LookupKind.Registration, "N3764D", Cancel)));
        await rig.Feed.LookUpAsync(LookupKind.Registration, "N3764D", Cancel);
        Assert.Equal("https://adsb.fi.example.com/v2/registration/N3764D", Assert.Single(rig.Net.Urls));
        Assert.NotNull(rig.Store.Find("a44cfd"));
        rig.Clock.Pass(121);
        await rig.Feed.LookUpAsync(LookupKind.Registration, "N3764D", Cancel);
        Assert.Equal(2, rig.Net.Asked.Count);
    }

    [Fact]
    public async Task The_key_goes_in_its_header()
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi") with { ApiKey = "secret" });
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms);
        await rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal("secret", Assert.Single(rig.Net.Asked[0].Headers.GetValues("x-api-key")));
        Assert.DoesNotContain("secret", rig.Net.Urls[0]);
    }
}
