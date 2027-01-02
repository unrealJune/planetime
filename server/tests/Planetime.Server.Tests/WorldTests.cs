using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Swim;

namespace Planetime.Server.Tests;

/// <summary>The world that is kept up to date in the turns nobody waits for.</summary>
public sealed class WorldTests : IAsyncDisposable
{
    private static readonly Bbox Tokyo = new(139, 35, 140.5, 36.2);
    private static readonly Bbox Everywhere = new(-180, -85, 180, 85);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("planetime-world-").FullName;
    private readonly List<World> _running = [];

    private static FeedRig Rig(int requestsPerDay = 0) => new(FeedRig.Source("adsb.fi", requestsPerDay) with { MinIntervalMs = 1 });

    private async Task<World> StartAsync(FeedRig rig, int minutesAfterLook = 0)
    {
        var memory = new WorldMemory(new ServerOptions { DataDir = _dir }, rig.Sources, rig.Borders, NullLogger<WorldMemory>.Instance);
        var world = new World(rig.Feed, rig.Store, rig.Borders, FeedRig.Airports, memory, new FeedsOptions { World = new WorldOptions { IntervalMs = 1, MinutesAfterLook = minutesAfterLook } }, rig.Clock, NullLogger<World>.Instance);
        _running.Add(world);
        await world.StartAsync(Cancel);
        return world;
    }

    private static Circle CircleOf(HttpRequestMessage request)
    {
        var at = request.RequestUri!.Segments;
        double Number(int fromEnd) => double.Parse(at[^fromEnd].Trim('/'), CultureInfo.InvariantCulture);
        return new Circle(Number(3), Number(2), (int)Number(1));
    }

    private static bool Is(Circle circle, Circle tile) => Math.Abs(circle.Lat - tile.Lat) < 0.01 && Math.Abs(circle.Lon - tile.Lon) < 0.01;

    /// <summary>Until nothing has been asked for a while, in real time.</summary>
    private static async Task<int> SettledAsync(FeedRig rig)
    {
        for (var (before, same) = (-1, 0); same < 8; await Task.Delay(25, Cancel))
        {
            var count = rig.Net.Asked.Count;
            (before, same) = (count, count == before ? same + 1 : 0);
        }
        return rig.Net.Asked.Count;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var world in _running)
        {
            await world.StopAsync(CancellationToken.None);
            world.Dispose();
        }
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A source that knows of nobody. Each answer takes a while, or the next turn would never come.</summary>
    private static void AnswerNobody(FeedRig rig) => rig.Net.Answer = _ =>
    {
        rig.Clock.Pass(0.1);
        return Sky.Answer(rig.Clock.Ms);
    };

    [Fact]
    public async Task It_starts_by_itself_where_there_are_the_most_airports_and_what_people_see_comes_first()
    {
        var rig = Rig();
        AnswerNobody(rig);
        var cape = Bbox.Around(-33.9, 18.5);
        await rig.Feed.LookAsync(cape, Cancel);
        await StartAsync(rig);
        await FeedRig.Until(() => rig.Net.Asked.Count > 30);
        int Airports(Circle circle) => FeedRig.Airports.All.Count(airport => airport.Iata is not null && circle.Contains(airport.Lat, airport.Lon));
        var circles = rig.Net.Asked.Skip(1).Select(CircleOf).ToList();
        var around = Tiles.Over(cape, LiveFeed.WideRadiusNm);
        Assert.All(around, tile => Assert.Contains(circles.Take(around.Count), circle => Is(circle, tile)));
        var airports = circles.Skip(around.Count).Take(20).Select(Airports).ToList();
        Assert.InRange(airports[^1], 30, 500);
        Assert.True(airports[0] > airports[^1]);
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 2)]
    public async Task No_place_is_asked_about_again_before_it_has_to_be(bool lookedAt, double minutes)
    {
        var rig = Rig();
        AnswerNobody(rig);
        await StartAsync(rig);
        // A whole round in little more than a minute, and then there is nothing to do.
        await FeedRig.Until(() => rig.Net.Asked.Count > 400);
        var round = await SettledAsync(rig);
        Assert.Equal(round, rig.Net.Asked.Select(CircleOf).Distinct().Count());
        if (lookedAt)
        {
            await rig.Feed.LookAsync(Tokyo, Cancel);
            round = await SettledAsync(rig);
        }
        var began = rig.Clock.Now;
        while (rig.Net.Asked.Count == round)
        {
            rig.Clock.Pass(5);
            await Task.Delay(20, Cancel);
        }
        // Counted from the end of the round, which took up to a minute and a half.
        Assert.InRange((rig.Clock.Now - began).TotalMinutes, minutes - 1.6, minutes + 0.3);
        if (lookedAt) Assert.Contains(Tiles.Over(Tokyo, LiveFeed.WideRadiusNm), tile => Is(CircleOf(rig.Net.Asked[round]), tile));
    }

    [Fact]
    public async Task It_can_be_told_to_wait_for_somebody_to_look_and_to_stop_after_them()
    {
        var rig = Rig();
        AnswerNobody(rig);
        await StartAsync(rig, minutesAfterLook: 10);
        // What is in memory is no reason to ask.
        rig.Feed.Recall(Tokyo);
        await Task.Delay(300, Cancel);
        Assert.Empty(rig.Net.Asked);

        await rig.Feed.LookAsync(Tokyo, Cancel);
        await FeedRig.Until(() => rig.Net.Asked.Count > 20);
        rig.Clock.Pass(TimeSpan.FromMinutes(11));
        var asked = await SettledAsync(rig);
        rig.Clock.Pass(TimeSpan.FromMinutes(11));
        await Task.Delay(200, Cancel);
        Assert.Equal(asked, rig.Net.Asked.Count);
    }

    [Fact]
    public async Task Every_place_with_an_airport_gets_its_turn_and_no_ocean_does()
    {
        var rig = Rig();
        AnswerNobody(rig);
        await StartAsync(rig);
        await FeedRig.Until(() => rig.Net.Asked.Count > 400);
        await SettledAsync(rig);
        var first = rig.Net.Asked.Select(CircleOf).ToList();
        Assert.InRange(first.Count, 500, 900);
        Assert.All(FeedRig.Airports.All.Where(airport => airport.Iata is not null && Math.Abs(airport.Lat) < 80), airport => Assert.Contains(first, circle => circle.Contains(airport.Lat, airport.Lon)));
        // The middle of the South Pacific.
        Assert.DoesNotContain(first, circle => circle.Contains(-45, -120));
    }

    [Fact]
    public async Task A_busy_place_comes_up_more_often_than_an_empty_one()
    {
        var rig = Rig();
        var (paris, sahara) = (Tiles.Over(Bbox.Around(48.9, 2.5), LiveFeed.WideRadiusNm)[0], Tiles.Over(Bbox.Around(23, 5), LiveFeed.WideRadiusNm)[0]);
        rig.Net.Answer = request =>
        {
            rig.Clock.Pass(1.5);
            return Sky.Answer(rig.Clock.Ms, aircraft: Is(CircleOf(request), paris) ? [.. Enumerable.Range(0, 300).Select(i => Sky.Plane($"{i:x6}", paris.Lat, paris.Lon))] : []);
        };
        await StartAsync(rig);
        for (var i = 1; i <= 5; i++) await FeedRig.Until(() => rig.Net.Asked.Count > i * 300);
        // That is 38 minutes.
        Assert.InRange(rig.Net.Asked.Count(request => Is(CircleOf(request), paris)), 6, 8);
        Assert.InRange(rig.Net.Asked.Count(request => Is(CircleOf(request), sahara)), 1, 3);
    }

    [Fact]
    public async Task With_a_daily_limit_only_what_people_look_at_is_asked_for()
    {
        var rig = Rig(requestsPerDay: 500);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, 400);
        await StartAsync(rig);
        await Task.Delay(200, Cancel);
        Assert.Empty(rig.Net.Asked);
        await rig.Feed.LookAsync(Tokyo, Cancel);
        await Task.Delay(300, Cancel);
        Assert.Single(rig.Net.Asked);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task After_any_trouble_it_keeps_quiet_for_five_minutes(HttpStatusCode trouble)
    {
        var rig = Rig();
        rig.Net.Answer = _ =>
        {
            rig.Clock.Pass(0.1);
            return rig.Net.Asked.Count < 10 ? Sky.Answer(rig.Clock.Ms) : new HttpResponseMessage(trouble);
        };
        await StartAsync(rig);
        await FeedRig.Until(() => rig.Net.Asked.Count == 10);
        await Task.Delay(50, Cancel);
        AnswerNobody(rig);
        rig.Clock.Pass(TimeSpan.FromMinutes(4.8));
        await Task.Delay(200, Cancel);
        Assert.Equal(10, rig.Net.Asked.Count);
        rig.Clock.Pass(TimeSpan.FromMinutes(0.3));
        await FeedRig.Until(() => rig.Net.Asked.Count > 12);
    }

    [Fact]
    public async Task Trouble_that_people_ran_into_counts_too()
    {
        var rig = Rig();
        rig.Net.Answer = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        await rig.Feed.LookAsync(Tokyo, Cancel);
        await StartAsync(rig);
        rig.Clock.Pass(1);
        await Task.Delay(300, Cancel);
        Assert.Single(rig.Net.Asked);
    }

    [Fact]
    public async Task What_our_own_service_covers_is_left_to_it()
    {
        var rig = new FeedRig(
            FeedRig.Source("swim", 0) with { Coverage = SwimCoverage.Area, IntervalMs = 5000, MaxRadiusNm = 1000 },
            FeedRig.Source("world", 0) with { MinIntervalMs = 1 });
        AnswerNobody(rig);
        await StartAsync(rig);
        await FeedRig.Until(() => rig.Net.Asked.Count > 400);
        await SettledAsync(rig);
        Assert.DoesNotContain(rig.Net.Urls, url => url.StartsWith("https://swim", StringComparison.Ordinal));
        var circles = rig.Net.Asked.Select(CircleOf).ToList();
        // All of it in Kansas, and some of it in Ontario.
        Assert.DoesNotContain(circles, circle => Sphere.Distance(circle.Lat, circle.Lon, 38.5, -98) < 150);
        Assert.Contains(circles, circle => circle.Contains(43.7, -79.6));
    }

    /// <summary>Right on the prime meridian, because a zero is easily lost in a file.</summary>
    [Fact]
    public async Task A_restart_forgets_neither_who_was_flying_nor_where_it_is_busy()
    {
        var before = Rig();
        before.Net.Answer = request =>
        {
            before.Clock.Pass(0.1);
            return Sky.Answer(before.Clock.Ms, aircraft: CircleOf(request).Contains(51.4, 0) ? [Sky.Plane("86e1a2", 51.4, 0), Sky.Plane("86e1a3", 51.4, 0, altitude: "ground", speed: 5)] : []);
        };
        var world = await StartAsync(before);
        await FeedRig.Until(() => before.Store.Count > 0);
        await world.StopAsync(Cancel);
        var seenAt = before.Store.Find("86e1a2")!.Aircraft.PositionAt;

        var after = Rig(requestsPerDay: 500);
        after.Clock.Now = before.Clock.Now;
        after.Clock.Pass(120);
        await StartAsync(after);
        await FeedRig.Until(() => after.Store.Count > 0);
        var aircraft = Assert.Single(after.Feed.Recall(Everywhere).Aircraft);
        Assert.Equal(("86e1a2", seenAt), (aircraft.Hex, aircraft.EstimatedSince));
        Assert.Empty(after.Net.Asked);
    }

    /// <summary>A gate, like those in <see cref="BlockedTests"/>: a place may have got another source since the file was written.</summary>
    [Fact]
    public void Nobody_comes_back_from_the_file_into_a_place_that_belongs_to_somebody_else()
    {
        WorldMemory Memory(FeedRig rig) => new(new ServerOptions { DataDir = _dir }, rig.Sources, rig.Borders, NullLogger<WorldMemory>.Instance);
        Report At(string hex, double lat, double lon, int source) => new(new Aircraft { Hex = hex, Shape = "jet", PositionAt = 1, Lat = lat, Lon = lon, Track = 90, Speed = 450, Altitude = 36_000 }, 1, source);
        var swim = FeedRig.Source("swim", 0) with { Coverage = SwimCoverage.Area };
        var world = FeedRig.Source("world", 0) with { MinIntervalMs = 1 };

        // On its own it knew the one over Ohio as well.
        Memory(new FeedRig(world)).Save(new Dictionary<string, int> { ["1 2"] = 3 }, [At("a00001", 40, -83, 0), At("86e1a2", 35.5, 139.5, 0)]);
        var (places, reports) = Memory(new FeedRig(swim, world)).Load();
        Assert.Equal(3, places["1 2"]);
        Assert.Equal(("86e1a2", 1), (Assert.Single(reports).Aircraft.Hex, reports[0].Source));
        // And nobody is taken over from a source that isn't there any more.
        Assert.Empty(Memory(new FeedRig(FeedRig.Source("other", 0))).Load().Reports);
        // Who stood in for our own service isn't written down, nor is what it has in memory itself.
        Memory(new FeedRig(swim, world)).Save(places, [At("a00001", 40, -83, 1), At("a00002", 40, -83, 0)]);
        Assert.Empty(Memory(new FeedRig(swim, world)).Load().Reports);
    }

    [Fact]
    public void A_restart_keeps_the_ways_they_came_and_who_is_over_an_ocean()
    {
        var rig = Rig();
        WorldMemory memory = new(new ServerOptions { DataDir = _dir }, rig.Sources, rig.Borders, NullLogger<WorldMemory>.Instance);
        void See(AircraftStore store, string hex, double lon, double lat = 45) => store.Apply([new Aircraft
        {
            Hex = hex, Callsign = "DLH1", Shape = "jet", Lat = lat, Lon = lon, Altitude = 36_000, Speed = 480, Track = 90, PositionAt = rig.Clock.Ms,
        }], rig.Clock.Ms);

        See(rig.Store, "3c0001", -60);
        rig.Clock.Pass(TimeSpan.FromHours(2));
        See(rig.Store, "3c0002", 8);
        rig.Clock.Pass(TimeSpan.FromMinutes(6));
        See(rig.Store, "3c0002", 9);
        rig.Store.Complete("3c0002", "DLH1", []);
        memory.Save(new Dictionary<string, int>(), rig.Store.Recent());

        AircraftStore after = new(rig.Clock, new Estimates(rig.Borders));
        after.Restore(memory.Load().Reports);
        Assert.Null(after.Find("3c0001"));
        var found = after.Find("3c0002")!;
        Assert.Equal((2, 8, true), (found.Trail.Count, found.Trail[0].Lon, found.PastAsked));
        Assert.Equal(rig.Store.Find("3c0002")!.Trail, found.Trail);

        rig.Clock.Pass(TimeSpan.FromHours(3));
        See(after, "3c0001", -10, 50);
        Assert.Equal([-60, -10], after.Find("3c0001")!.Trail.Select(point => point.Lon));
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("")]
    public async Task A_broken_file_is_no_reason_not_to_start(string content)
    {
        File.WriteAllText(Path.Combine(_dir, "world.json.gz"), content);
        var rig = Rig();
        AnswerNobody(rig);
        await StartAsync(rig);
        await FeedRig.Until(() => rig.Net.Asked.Count > 5);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("Feeds:World:Enabled", "false", false)]
    [InlineData("PLANETIME_REPLAY", "1", false)]
    public void It_is_on_unless_switched_off_and_never_in_a_simulated_sky(string? key, string? value, bool there)
    {
        Dictionary<string, string> settings = new() { ["Feeds:World:Enabled"] = "true" };
        if (key is not null) settings[key] = value!;
        // Development, because there is no simulated sky anywhere else.
        using var app = new TestApp(environment: "Development", settings: settings);
        Assert.Equal(there, app.Services.GetServices<IHostedService>().OfType<World>().Any());
    }
}
