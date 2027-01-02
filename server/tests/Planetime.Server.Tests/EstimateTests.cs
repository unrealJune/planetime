using System.Net;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Swim;

namespace Planetime.Server.Tests;

/// <summary>Where an aircraft should be by now, from one report.</summary>
public sealed class EstimateTests
{
    private const long Start = 1_798_828_818_000;
    private readonly Estimates _estimates = new(new Borders([]));

    private static Aircraft Jet(double lat = 35, double lon = 139, double? track = 60, int? speed = 480, int? altitude = 36_000, int? rate = 0, bool onGround = false, string shape = "jet") => new()
    {
        Hex = "86e1a2", Callsign = "ANA12", Shape = shape, Lat = lat, Lon = lon, Track = track, Speed = speed, Altitude = altitude, VerticalRate = rate, OnGround = onGround, PositionAt = Start,
    };

    private static Way To(Aircraft from, string airport)
    {
        var to = FeedRig.Airports.Find(airport)!;
        return new Way(to, Sphere.Bearing(from.Lat, from.Lon, to.Lat, to.Lon), Sphere.Distance(from.Lat, from.Lon, to.Lat, to.Lon));
    }

    private Aircraft? After(double minutes, Aircraft from, Way? way = null) => _estimates.At(from, 0, way ?? Way.Unknown, Start + (long)(minutes * 60_000));

    [Fact]
    public void Without_a_route_it_goes_straight_on()
    {
        var from = Jet();
        var there = After(15, from)!;
        Assert.Equal(120, Sphere.Distance(35, 139, there.Lat, there.Lon), 0.5);
        Assert.Equal(60, Sphere.Bearing(35, 139, there.Lat, there.Lon), 0.1);
        // A great circle bends on the map, and the nose with it.
        Assert.InRange(there.Track!.Value, 60.5, 62.5);
        Assert.Equal((480, 36_000, 0), (there.Speed, there.Altitude, there.VerticalRate));
        Assert.Equal((Start + 15 * 60_000, (long?)Start), (there.PositionAt, there.EstimatedSince));
        Assert.Equal((from.Hex, from.Callsign, from.Shape), (there.Hex, there.Callsign, there.Shape));
    }

    [Fact]
    public void Towards_a_known_destination_it_turns_little_by_little()
    {
        // Leaving Tokyo to the east, and bound for Fukuoka in the west-southwest.
        var from = Jet(35.5, 139.8, track: 140);
        var way = To(from, "RJFF");
        var (track, left) = (140.0, way.DistanceNm);
        for (var second = 10; second <= 1200; second += 10)
        {
            var there = After(second / 60.0, from, way)!;
            Assert.InRange(Sphere.Turn(track, there.Track!.Value), 0, 15);
            (track, left) = (there.Track.Value, Sphere.Distance(there.Lat, there.Lon, way.Destination!.Lat, way.Destination.Lon));
        }
        Assert.InRange(Sphere.Turn(track, way.Course), 0, 15);
        Assert.InRange(left, way.DistanceNm - 165, way.DistanceNm - 120);
    }

    [Fact]
    public void It_comes_down_slows_down_and_ends_where_it_lands()
    {
        var from = Jet(34, 133, track: 250);
        var way = To(from, "RJFF");
        Assert.InRange(way.DistanceNm, 125, 135);
        Assert.Equal(36_000, After(1, from, way)!.Altitude);
        var near = After(13, from, way)!;
        Assert.InRange(near.Altitude!.Value, 5_000, 12_000);
        Assert.Equal((210, true), (near.Speed, near.VerticalRate < -500));
        // 90 miles at 480 knots and 37 at 210.
        Assert.NotNull(After(21, from, way));
        Assert.Null(After(23, from, way));
    }

    [Fact]
    public void A_climb_goes_on_for_a_few_minutes_and_makes_it_faster()
    {
        var from = Jet(speed: 250, altitude: 5_000, rate: 2_000);
        var soon = After(3, from)!;
        Assert.Equal((11_000, 1_984), (soon.Altitude, soon.VerticalRate));
        Assert.InRange(soon.Speed!.Value, 300, 320);
        var later = After(20, from)!;
        Assert.Equal((15_000, 0, 450), (later.Altitude, later.VerticalRate, later.Speed));
        Assert.InRange(Sphere.Distance(from.Lat, from.Lon, later.Lat, later.Lon), 125, 140);
    }

    public static TheoryData<string, double, bool> Limits => new()
    {
        { "cruising", 29, true }, { "cruising", 31, false },
        { "low and coming in", 2.5, true }, { "low and coming in", 3.5, false },
        { "coming down from high up", 9, true }, { "coming down from high up", 11, false },
        { "slow", 1, false }, { "on the ground", 1, false }, { "parked", 1, false }, { "without a heading", 1, false }, { "without a speed", 1, false },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public void A_guess_that_is_worth_nothing_is_not_made(string who, double minutes, bool worthIt)
    {
        var aircraft = who switch
        {
            "cruising" => Jet(),
            "low and coming in" => Jet(speed: 180, altitude: 4_000, rate: -800),
            "coming down from high up" => Jet(altitude: 24_000, rate: -1_800),
            "slow" => Jet(speed: 110, altitude: 3_000, shape: "light"),
            "on the ground" => Jet(speed: 160, altitude: null, onGround: true),
            "parked" => Jet(speed: 0, altitude: null, onGround: true),
            "without a heading" => Jet(track: null),
            _ => Jet(speed: null),
        };
        Assert.Equal(worthIt, After(minutes, aircraft) is not null);
    }

    [Fact]
    public void Nothing_impossible_ever_comes_out()
    {
        var random = new Random(7);
        string[] airports = ["RJFF", "EGLL", "NZAA", "KLAX", "SCEL", "ENSB"];
        for (var i = 0; i < 20_000; i++)
        {
            var from = Jet(
                random.NextDouble() * 178 - 89, random.NextDouble() * 360 - 180, random.NextDouble() * 360, random.Next(0, 2_000),
                random.Next(10) == 0 ? null : random.Next(-1_000, 60_000), random.Next(-9_000, 9_000), shape: i % 2 == 0 ? "jet" : "light");
            if (After(random.NextDouble() * 32, from, i % 3 == 0 ? null : To(from, airports[i % airports.Length])) is not { } there) continue;
            Assert.InRange(there.Lat, -90, 90);
            Assert.InRange(there.Lon, -180, 180);
            Assert.InRange(there.Track!.Value, 0, 360);
            Assert.InRange(there.Altitude ?? 0, Math.Min(0, from.Altitude ?? 0) - 100, Math.Max(37_000, from.Altitude ?? 0) + 100);
            Assert.InRange(Sphere.Distance(from.Lat, from.Lon, there.Lat, there.Lon), 0, Estimates.FurthestNm + 1);
        }
    }
}

/// <summary>What people are shown of places that nobody has asked about lately.</summary>
public sealed class KnownTests
{
    private static readonly Bbox Japan = new(128, 30, 147, 46);
    private static readonly Bbox Tokyo = new(139, 35, 140.5, 36.2);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static FeedRig Rig(params string[] aircraft)
    {
        var rig = new FeedRig(FeedRig.Source("adsb.fi", requestsPerDay: 0));
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: aircraft);
        return rig;
    }

    private static IEnumerable<string> Hexes(LiveView view) => view.Aircraft.Select(aircraft => aircraft.Hex).Order();

    [Fact]
    public async Task What_is_in_memory_is_told_at_once_and_nobody_is_asked()
    {
        var rig = Rig(Sky.Plane("86e1a2", 35.5, 139.2, speed: 480, track: 90));
        var empty = rig.Feed.Recall(Tokyo);
        Assert.Equal((0L, null, 0), (empty.RefreshAfterMs, empty.Feed.AgeMs, empty.Aircraft.Count));
        Assert.Equal(("live", "adsb.fi", 0L), (empty.Feed.State, empty.Feed.Source, rig.Feed.LookedAt));

        await rig.Feed.LookAsync(Tokyo, Cancel);
        rig.Clock.Pass(30);
        Assert.Null(Assert.Single(rig.Feed.Recall(Tokyo).Aircraft).EstimatedSince);

        rig.Clock.Pass(210);
        var guessed = rig.Feed.Recall(Tokyo);
        var aircraft = Assert.Single(guessed.Aircraft);
        Assert.Equal((rig.Clock.Ms, rig.Clock.Ms - 240_000), (aircraft.PositionAt, aircraft.EstimatedSince));
        Assert.Equal(139.2 + 32 / 60.0 / Math.Cos(double.DegreesToRadians(35.5)), aircraft.Lon, 0.01);
        Assert.Equal((0L, 240_000), (guessed.RefreshAfterMs, guessed.Feed.AgeMs));
        Assert.Single(rig.Net.Asked);
        // It has flown out of the place it was seen in, and is in the next.
        rig.Clock.Pass(600);
        Assert.Empty(rig.Feed.Recall(Tokyo).Aircraft);
        Assert.Single(rig.Feed.Recall(Japan).Aircraft);
    }

    [Fact]
    public async Task Whoever_should_have_been_there_and_was_not_is_gone_until_seen_again()
    {
        var rig = Rig(Sky.Plane("86e1a2", 35.5, 139.5), Sky.Plane("86e1a3", 35.6, 139.5));
        await rig.Feed.LookAsync(Tokyo, Cancel);
        rig.Clock.Pass(9);
        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Plane("86e1a3", 35.6, 139.52)]);
        Assert.Equal(["86e1a3"], Hexes(await rig.Feed.LookAsync(Tokyo, Cancel)));
        Assert.Equal(["86e1a3"], Hexes(rig.Feed.Recall(Japan)));
        rig.Clock.Pass(120);
        Assert.Equal(["86e1a3"], Hexes(rig.Feed.Recall(Japan)));

        rig.Net.Answer = _ => Sky.Answer(rig.Clock.Ms, aircraft: [Sky.Plane("86e1a2", 35.5, 139.9), Sky.Plane("86e1a3", 35.6, 139.9)]);
        await rig.Feed.LookAsync(Tokyo, Cancel);
        rig.Clock.Pass(120);
        Assert.Equal(["86e1a2", "86e1a3"], Hexes(rig.Feed.Recall(Japan)));
    }

    [Fact]
    public void Who_has_flown_out_of_a_circle_is_not_missed_in_it()
    {
        var clock = new FakeClock();
        var store = new AircraftStore(clock, new Estimates(new Borders([])));
        // To the east at eight miles a minute: one is well inside all the time, one leaves, and one is at the edge by then.
        Aircraft At(string hex, double milesEast) => new() { Hex = hex, Shape = "jet", Lat = 0, Lon = milesEast / 60, Track = 90, Speed = 480, Altitude = 36_000, PositionAt = clock.Ms };
        store.Apply([At("inside", 0), At("leaves", 90), At("edge", 52)], clock.Ms);
        clock.Pass(300);
        store.Miss(new Circle(0, 0, 100), clock.Ms, (_, _) => true);
        Assert.Equal(["edge", "leaves"], store.In(new Bbox(-5, -5, 5, 5)).Select(aircraft => aircraft.Hex).Order());
        // Nor does an answer count where it has nothing to say.
        clock.Pass(6);
        store.Miss(new Circle(0, 2, 200), clock.Ms, (_, _) => false);
        Assert.Equal(2, store.In(new Bbox(-5, -5, 5, 5)).Count);
    }

    [Fact]
    public async Task While_the_source_is_down_everybody_flies_on_and_slow_ones_wait_where_they_were()
    {
        var rig = Rig(Sky.Plane("86e1a2", 35.5, 139.2, speed: 200), Sky.Plane("86e1a3", 35.6, 139.5, speed: 90, altitude: 2_000), Sky.Plane("86e1a4", 35.5, 139.5, speed: 12, altitude: "ground"));
        await rig.Feed.LookAsync(Tokyo, Cancel);
        rig.Net.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        rig.Clock.Pass(300);
        var view = await rig.Feed.LookAsync(Tokyo, Cancel);
        Assert.Equal(("down", 300_000), (view.Feed.State, view.Feed.AgeMs));
        Assert.Equal(["86e1a2", "86e1a3"], Hexes(view));
        Assert.Equal([true, false], view.Aircraft.OrderBy(aircraft => aircraft.Hex).Select(aircraft => aircraft.EstimatedSince is not null));
        rig.Clock.Pass(1_800);
        Assert.Empty((await rig.Feed.LookAsync(Tokyo, Cancel)).Aircraft);
    }

    [Fact]
    public async Task A_route_bends_the_guess_as_soon_as_it_is_here_and_never_holds_up_an_answer()
    {
        var rig = Rig(Sky.Plane("86e1a2", 33.7, -84.2, "DAL12", speed: 480, track: 90));
        var atlanta = new Bbox(-90, 30, -70, 45);
        rig.RouteFiles.Hold = new TaskCompletionSource();
        rig.RouteFiles.Answer = _ => FakeNet.Csv(RoutesTests.Delta);
        var seen = await rig.Feed.LookAsync(new Bbox(-85, 33, -83, 34.5), Cancel);
        // Nobody has looked at the map yet as far as routes are concerned, so no file is asked for.
        await Task.Delay(50, Cancel);
        Assert.Empty(rig.RouteFiles.Asked);
        rig.Itineraries.Want(seen.Aircraft, lookedAt: true);
        rig.Clock.Pass(900);
        Assert.InRange(Assert.Single(rig.Feed.Recall(atlanta).Aircraft).Lat, 33, 34);

        rig.RouteFiles.Hold.SetResult();
        // To Boston, in the northeast.
        await FeedRig.Until(() => rig.Feed.Recall(atlanta).Aircraft is [{ Lat: > 34.5 }]);
        Assert.Single(rig.RouteFiles.Asked);
    }

    /// <summary>Seen on 2027-01-01: bound for Frankfurt in the northwest, and heading for the pole.</summary>
    [Fact]
    public async Task With_an_ocean_ahead_it_keeps_its_heading_even_when_its_route_is_known()
    {
        var rig = Rig(Sky.Plane("86e40e", 36.0145, 142.5451, "JAL407", speed: 585, track: 44.8));
        rig.RouteFiles.Answer = _ => FakeNet.Csv("Callsign,Code,Number,AirlineCode,AirportCodes\r\nJAL407,JAL,407,JAL,RJAA-EDDF\r\n");
        var seen = await rig.Feed.LookAsync(new Bbox(142, 35.5, 143, 36.5), Cancel);
        IReadOnlyList<Airport>? stops = null;
        await FeedRig.Until(() =>
        {
            // As each look at the map does.
            rig.Itineraries.Want(seen.Aircraft, lookedAt: true);
            return rig.Itineraries.TryFind("JAL407", out stops);
        });
        Assert.Equal(true, Legs.Choose(Legs.Of(stops!), seen.Aircraft[0])?.Likely);

        rig.Clock.Pass(900);
        var there = Assert.Single(rig.Feed.Recall(new Bbox(130, 30, 160, 50)).Aircraft);
        Assert.NotNull(there.EstimatedSince);
        Assert.Equal(44.8, Sphere.Bearing(36.0145, 142.5451, there.Lat, there.Lon), 1);
    }
}

/// <summary>
/// SWIM leaves some aircraft out on purpose, and others know them. A guess must not bring them back. These are a gate.
/// </summary>
public sealed class BlockedTests
{
    private static readonly Bbox Lakes = new(-90, 38, -70, 50);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FeedRig _rig = new(
        FeedRig.Source("swim", 0) with { Coverage = SwimCoverage.Area, IntervalMs = 5000, MaxRadiusNm = 1000 },
        FeedRig.Source("world", 0));
    private string[] _swim = [], _world = [];

    public BlockedTests() => _rig.Net.Answer = request => Sky.Answer(_rig.Clock.Ms, aircraft: IsSwim(request) ? _swim : _world);

    private static bool IsSwim(HttpRequestMessage request) => request.RequestUri!.Host.StartsWith("swim", StringComparison.Ordinal);
    private IEnumerable<string> Shown => _rig.Feed.Recall(Lakes).Aircraft.Select(aircraft => aircraft.Hex).Order();

    private void Report(int source, params (string Hex, double Lat, double Lon, double Track)[] aircraft) => _rig.Store.Apply(
        aircraft.Select(each => new Aircraft { Hex = each.Hex, Shape = "jet", Lat = each.Lat, Lon = each.Lon, Track = each.Track, Speed = 480, Altitude = 36_000, PositionAt = _rig.Clock.Ms }), _rig.Clock.Ms, source);

    [Fact]
    public void A_guess_never_carries_anybody_over_the_border_into_the_United_States()
    {
        // From Toronto: one flies south over Lake Ontario to Buffalo, one stays in Canada.
        Report(1, ("c00001", 43.9, -79.4, 170), ("c00002", 44.2, -79.4, 20));
        _rig.Clock.Pass(90);
        Assert.Equal(["c00001", "c00002"], Shown);
        for (var minute = 0; minute < 28; minute++)
        {
            _rig.Clock.Pass(60);
            Assert.All(_rig.Feed.Recall(new Bbox(-180, -90, 180, 90)).Aircraft, aircraft => Assert.False(SwimCoverage.Area.Contains(aircraft.Lat, aircraft.Lon)));
        }
        Assert.DoesNotContain("c00001", Shown);
    }

    [Fact]
    public void Nor_out_of_it_where_somebody_else_knows_better()
    {
        Report(0, ("a00001", 43, -78.7, 330), ("a00002", 42, -78, 180));
        _rig.Clock.Pass(300);
        Assert.Equal(["a00002"], Shown);
    }

    [Fact]
    public void Who_was_only_seen_because_the_first_source_was_down_is_not_flown_on()
    {
        Report(1, ("a00001", 40, -80, 90));
        _rig.Store.Apply([new Aircraft { Hex = "a00003", Shape = "light", Lat = 40, Lon = -81, Track = 90, Speed = 90, Altitude = 3_000, PositionAt = _rig.Clock.Ms }], _rig.Clock.Ms, source: 1);
        _rig.Clock.Pass(90);
        Assert.Empty(Shown);
    }

    [Fact]
    public async Task Who_crosses_the_border_and_is_left_out_there_is_gone_at_once()
    {
        _world = [Sky.Plane("c00001", 43.75, -79.3, track: 180)];
        var border = new Bbox(-80.5, 42.7, -78.5, 44);
        Assert.Equal(["c00001"], (await _rig.Feed.LookAsync(border, Cancel)).Aircraft.Select(aircraft => aircraft.Hex));
        // It has flown into the area of the source that says nothing about it, and the other one still sees it.
        _rig.Clock.Pass(31);
        _world = [Sky.Plane("c00001", 42.9, -78.8, track: 180)];
        await _rig.Feed.LookAsync(border, Cancel);
        await FeedRig.Until(() => _rig.Net.Urls.Count(url => url.StartsWith("https://world", StringComparison.Ordinal)) >= 2 && !_rig.Feed.Recall(border).Aircraft.Any());
    }

    [Fact]
    public async Task A_view_over_the_border_has_both_sides()
    {
        _swim = [Sky.Plane("a00001", 42.3, -83.3), Sky.Plane("~00001", 42.6, -81.8)];
        _world = [Sky.Plane("a00002", 42.3, -83.4), Sky.Plane("c00001", 42.6, -81.8)];
        // Detroit in the middle, and Ontario to the right of it.
        var view = await _rig.Feed.LookAsync(new Bbox(-84.6, 41.9, -81.6, 43), Cancel);
        Assert.Equal(["a00001", "c00001"], view.Aircraft.Select(aircraft => aircraft.Hex).Order());
        Assert.Equal("swim", view.Feed.Source);
    }
}
