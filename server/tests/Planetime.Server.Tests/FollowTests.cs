using System.Net;
using System.Text.Json;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Swim;

namespace Planetime.Server.Tests;

/// <summary>Whoever opens an aircraft or looks at a place gets what is true now. An estimate only fills the time until then.</summary>
public sealed class FollowTests
{
    private static readonly Bbox Tokyo = new(139, 35, 140.5, 36.2);
    private static readonly Bbox Paris = Bbox.Around(48.9, 2.5);
    private static readonly Bbox India = new(68, 8, 90, 30);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static bool IsByAddress(string url) => url.Contains("/hex/", StringComparison.Ordinal);

    /// <summary>An aircraft over Tokyo, last seen two minutes ago. Requests have to wait for each other.</summary>
    private static async Task<FeedRig> LongAgoAsync(int minIntervalMs = 300, string hexPath = "hex/{hex}")
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi", 0) with { MinIntervalMs = minIntervalMs, HexPath = hexPath, IntervalMs = 5000 });
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Plane("86e1a2", 35.5, 139.5)]);
        await rig.Feed.LookAsync(Tokyo, Cancel);
        rig.Clock.Pass(120);
        Assert.NotNull(rig.Store.Find("86e1a2")!.Now!.EstimatedSince);
        return rig;
    }

    private static Task<LiveView> OpenAsync(FeedRig rig, CancellationToken? cancel = null) => rig.Feed.FollowAsync(rig.Store.Find("86e1a2")!, cancel ?? Cancel);

    [Fact]
    public async Task An_estimate_is_asked_for_by_its_address_before_anything_that_is_only_renewed()
    {
        var rig = await LongAgoAsync();
        rig.Net.Answer = request => Sky.Answer(rig.Clock.Ms, aircraft: IsByAddress(request.RequestUri!.AbsoluteUri) ? [Sky.Plane("86e1a2", 35.45, 139.8)] : []);
        await rig.Feed.LookAsync(Paris, Cancel);
        // The next turn is not free yet, and a part of the world is in line for it.
        var world = rig.Feed.RenewAsync(rig.Feed.Pieces(Tiles.Over(India, LiveFeed.WideRadiusNm)[0]), _ => 1, Cancel);
        var view = await OpenAsync(rig);
        Assert.Equal("https://adsb.fi.example.com/v2/hex/86e1a2", rig.Net.Urls[^1]);
        Assert.Equal(3, rig.Net.Asked.Count);
        Assert.False(world.IsCompleted);
        Assert.Equal((5000, 0), (view.RefreshAfterMs, view.Feed.AgeMs));
        var now = rig.Store.Find("86e1a2")!.Now!;
        Assert.Equal((35.45, 139.8, null), (now.Lat, now.Lon, now.EstimatedSince));

        rig.Clock.Pass(1);
        Assert.True(await world);
        // From here on it goes with its surroundings, like every other.
        rig.Clock.Pass(5);
        await OpenAsync(rig);
        Assert.Contains("/point/", rig.Net.Urls[^1]);
    }

    [Fact]
    public async Task Who_is_not_seen_by_anybody_stays_an_estimate_and_is_not_asked_for_over_and_over()
    {
        var rig = await LongAgoAsync(0);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms);
        for (var i = 0; i < 5; i++)
        {
            var view = await OpenAsync(rig);
            Assert.Equal(5000, view.RefreshAfterMs);
            Assert.NotNull(rig.Store.Find("86e1a2")!.Now!.EstimatedSince);
            rig.Clock.Pass(5);
        }
        Assert.Single(rig.Net.Urls, IsByAddress);
        rig.Clock.Pass(6);
        await OpenAsync(rig);
        Assert.Equal(2, rig.Net.Urls.Count(IsByAddress));
    }

    [Fact]
    public async Task Everyone_who_has_it_open_asks_once_and_who_closes_it_leaves_the_line()
    {
        var rig = await LongAgoAsync();
        rig.Net.Answer = request => Sky.Answer(rig.Clock.Ms, aircraft: IsByAddress(request.RequestUri!.AbsoluteUri) ? [Sky.Plane("86e1a2", 35.45, 139.8)] : []);
        await rig.Feed.LookAsync(Paris, Cancel);
        using var closed = new CancellationTokenSource();
        var opened = OpenAsync(rig, closed.Token);
        await Task.Delay(50, Cancel);
        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opened);
        await Task.Delay(400, Cancel);
        Assert.DoesNotContain(rig.Net.Urls, IsByAddress);

        await Task.WhenAll(OpenAsync(rig), OpenAsync(rig), OpenAsync(rig));
        Assert.Single(rig.Net.Urls, IsByAddress);
    }

    [Fact]
    public async Task A_source_that_cannot_be_asked_by_address_is_asked_about_the_place()
    {
        var rig = await LongAgoAsync(0, hexPath: "");
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Plane("86e1a2", 35.5, 139.75)]);
        await OpenAsync(rig);
        Assert.Equal(2, rig.Net.Asked.Count);
        Assert.Null(rig.Store.Find("86e1a2")!.Now!.EstimatedSince);
    }

    [Fact]
    public async Task While_the_source_is_down_the_estimate_is_all_there_is()
    {
        var rig = await LongAgoAsync(0);
        rig.Net.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal("down", (await OpenAsync(rig)).Feed.State);
        Assert.Equal("down", (await OpenAsync(rig)).Feed.State);
        Assert.NotNull(rig.Store.Find("86e1a2")!.Now!.EstimatedSince);
        Assert.Equal(2, rig.Net.Asked.Count);
    }

    [Fact]
    public async Task A_slow_answer_is_not_waited_for_and_comes_with_the_next_question()
    {
        using var app = new TestApp();
        async Task<JsonElement> Get(string path) => await app.Client().GetFromJsonAsync<JsonElement>(path, Cancel);
        app.Feed.Answer = request => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("a44cfd", 39.2, IsByAddress(request.RequestUri!.AbsoluteUri) ? -84.1 : -84.6)]);
        await Get("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6");
        var seenAt = app.Clock.Ms;
        app.Clock.Pass(120);
        app.Feed.Hold = new TaskCompletionSource();
        var body = await Get("/api/v1/aircraft/a44cfd");
        Assert.Equal((1000, seenAt), (body.GetProperty("refreshAfterMs").GetInt32(), body.GetProperty("aircraft").GetProperty("estimatedSince").GetInt64()));

        app.Feed.Hold.SetResult();
        await FeedRig.Until(() => Get("/api/v1/aircraft/a44cfd").Result.GetProperty("aircraft").GetProperty("estimatedSince").ValueKind is JsonValueKind.Null);
        Assert.Single(app.Feed.Urls, IsByAddress);
    }

    /// <summary>A gate, like those in <see cref="BlockedTests"/>.</summary>
    [Theory]
    [InlineData("swim/hex/{hex}")]
    [InlineData("")]
    public async Task Asking_by_address_brings_nobody_back_whom_our_own_service_leaves_out(string path)
    {
        var rig = new FeedRig(FeedRig.Source("swim", 0) with { Coverage = SwimCoverage.Area, IntervalMs = 5000, MaxRadiusNm = 1000, HexPath = path }, FeedRig.Source("world", 0));
        Aircraft Plane(string hex, double lat, double lon) => new() { Hex = hex, Shape = "jet", Lat = lat, Lon = lon, Track = 270, Speed = 450, Altitude = 36_000, PositionAt = rig.Clock.Ms };
        // Over Ontario and flying on there, as far as anybody knows. It has turned south since.
        rig.Store.Apply([Plane("c00001", 44.5, -79)], rig.Clock.Ms, source: 1);
        // Over Pennsylvania, and our own service has stopped talking about it.
        rig.Store.Apply([Plane("a00001", 41, -77)], rig.Clock.Ms, source: 0);
        rig.Clock.Pass(90);
        rig.Net.Answer = request => Sky.Answer(rig.Clock.Ms, aircraft: request.RequestUri!.Host.StartsWith("swim", StringComparison.Ordinal) ? [] : request.RequestUri.AbsolutePath.Contains("c00001", StringComparison.Ordinal) ? [Sky.Plane("c00001", 42.5, -78)] : [Sky.Plane("a00001", 41, -77.3)]);

        foreach (var hex in new[] { "c00001", "a00001" })
        {
            Assert.NotNull(rig.Store.Find(hex)!.Now);
            await rig.Feed.FollowAsync(rig.Store.Find(hex)!, Cancel);
            Assert.Null(rig.Store.Find(hex)!.Now);
        }
        Assert.Empty(rig.Feed.Recall(new Bbox(-90, 38, -70, 50)).Aircraft);
    }

    [Fact]
    public async Task A_place_somebody_looks_at_goes_before_the_world_and_what_is_remembered_does_not_count()
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi", 0) with { MinIntervalMs = 200 });
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms);
        var tiles = Tiles.Over(India, LiveFeed.WideRadiusNm).Take(24).ToList();
        foreach (var tile in tiles)
        {
            rig.Clock.Pass(1);
            Assert.True(await rig.Feed.RenewAsync(rig.Feed.Pieces(tile), _ => 1, Cancel));
        }
        rig.Clock.Pass(120);
        await rig.Feed.LookAsync(Paris, Cancel);
        var world = rig.Feed.RenewAsync(rig.Feed.Pieces(Tiles.Over(Tokyo, LiveFeed.WideRadiusNm)[0]), _ => 1, Cancel);

        // All of India is in memory, two minutes old. It is asked for again all the same, from the middle outward.
        for (var i = 0; i < 3; i++)
        {
            var view = await rig.Feed.LookAsync(India, Cancel);
            Assert.Equal(500, view.RefreshAfterMs);
            Assert.Equal(rig.Net.Urls[i], rig.Net.Urls[^1]);
            Assert.Equal(26 + i, rig.Net.Asked.Count);
        }
        Assert.False(world.IsCompleted);
        rig.Clock.Pass(1);
        Assert.True(await world);
    }
}
