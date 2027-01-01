using System.Net;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Swim;

namespace Planetime.Server.Tests;

/// <summary>SWIM for the United States, and somebody else for the rest of the world.</summary>
public sealed class CoverageTests
{
    private static readonly Bbox Cincinnati = new(-84.9, 38.9, -84.4, 39.3);
    private static readonly Bbox London = new(-0.8, 51.2, 0.2, 51.8);
    private static readonly Bbox Toronto = new(-80, 43.3, -79, 44);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly FeedRig _rig = new(
        FeedRig.Source("swim", 0) with { Coverage = SwimCoverage.Area, IntervalMs = 5000, MaxRadiusNm = 1000 },
        FeedRig.Source("world"));
    private string[] _swim = [], _world = [];

    public CoverageTests() => _rig.Net.Answer = request => Sky.Answer(_rig.Clock.Ms, aircraft: IsSwim(request) ? _swim : _world);

    private static bool IsSwim(HttpRequestMessage request) => request.RequestUri!.Host.StartsWith("swim", StringComparison.Ordinal);
    private static IEnumerable<string> Hexes(LiveView view) => view.Aircraft.Select(aircraft => aircraft.Hex).Order();

    [Theory]
    [InlineData("New York", 40.64, -73.78), InlineData("Buffalo", 42.94, -78.73), InlineData("Detroit", 42.21, -83.35), InlineData("Seattle", 47.45, -122.31)]
    [InlineData("Bellingham", 48.79, -122.54), InlineData("San Diego", 32.73, -117.19), InlineData("El Paso", 31.81, -106.38), InlineData("Brownsville", 25.91, -97.43)]
    [InlineData("Key West", 24.56, -81.76), InlineData("Nassau", 25.04, -77.47), InlineData("San Juan", 18.44, -66), InlineData("Honolulu", 21.32, -157.92)]
    [InlineData("Anchorage", 61.17, -150), InlineData("Ketchikan", 55.36, -131.71), InlineData("Duluth", 46.84, -92.19), InlineData("Bangor", 44.81, -68.83)]
    public void Knows_the_United_States(string city, double lat, double lon) => Assert.True(SwimCoverage.Area.Contains(lat, lon), city);

    [Theory]
    [InlineData("Toronto", 43.68, -79.63), InlineData("Ottawa", 45.32, -75.67), InlineData("Montreal", 45.47, -73.74), InlineData("Halifax", 44.88, -63.51)]
    [InlineData("Vancouver", 49.19, -123.18), InlineData("Victoria", 48.65, -123.43), InlineData("Winnipeg", 49.91, -97.24), InlineData("Whitehorse", 60.71, -135.07)]
    [InlineData("Tijuana", 32.52, -116.97), InlineData("Juarez", 31.64, -106.43), InlineData("Monterrey", 25.78, -100.11), InlineData("Cancun", 21.04, -86.87)]
    [InlineData("Havana", 22.99, -82.41), InlineData("Santo Domingo", 18.43, -69.67), InlineData("London", 51.47, -0.45), InlineData("Tokyo", 35.55, 139.78)]
    [InlineData("Sydney", -33.95, 151.18), InlineData("Anadyr", 64.73, 177.74)]
    public void And_nowhere_else(string city, double lat, double lon) => Assert.False(SwimCoverage.Area.Contains(lat, lon), city);

    [Fact]
    public async Task At_home_nobody_else_is_asked()
    {
        _swim = [Sky.Plane("a00001", 39.1, -84.6)];
        var view = await _rig.Feed.LookAsync(Cincinnati, Cancel);
        Assert.Equal(["a00001"], Hexes(view));
        Assert.Equal(("swim", "live", 5000L), (view.Feed.Source, view.Feed.State, view.RefreshAfterMs));
        Assert.StartsWith("https://swim.", Assert.Single(_rig.Net.Urls));
    }

    [Fact]
    public async Task Abroad_the_other_source_answers_at_its_own_pace()
    {
        _world = [Sky.Plane("400001", 51.5, -0.3)];
        var view = await _rig.Feed.LookAsync(London, Cancel);
        Assert.Equal(["400001"], Hexes(view));
        Assert.Equal(("world", "live", 8000L), (view.Feed.Source, view.Feed.State, view.RefreshAfterMs));
    }

    [Fact]
    public async Task Across_the_border_each_side_has_its_own_source()
    {
        // Buffalo twice: one aircraft that SWIM shows, and one that only the other source gives away.
        _swim = [Sky.Plane("a00001", 42.9, -78.7), Sky.Plane("~00001", 43.7, -79.6)];
        _world = [Sky.Plane("a00001", 42.9, -78.7), Sky.Plane("a00002", 42.9, -78.6), Sky.Plane("c00001", 43.7, -79.6)];
        var around = new Bbox(-80.5, 42.7, -78.5, 44);
        Assert.False(SwimCoverage.Area.Contains(around.CentreLat, around.CentreLon));
        Assert.Equal(["a00001", "c00001"], Hexes(await _rig.Feed.LookAsync(around, Cancel)));
        Assert.Null(_rig.Store.Find("a00002"));
    }

    [Fact]
    public async Task A_circle_that_reaches_over_the_border_does_not_speak_for_the_other_side()
    {
        // Half the Great Lakes, from Cleveland.
        await _rig.Feed.LookAsync(new Bbox(-86, 38, -77.4, 44.6), Cancel);
        Assert.Single(_rig.Net.Urls);
        _world = [Sky.Plane("c00001", 43.7, -79.6)];
        Assert.Equal(["c00001"], Hexes(await _rig.Feed.LookAsync(Toronto, Cancel)));
    }

    [Fact]
    public async Task Without_SWIM_the_other_source_has_both_sides()
    {
        _rig.Net.Answer = request => IsSwim(request) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Sky.Answer(_rig.Clock.Ms, aircraft: _world);
        _world = [Sky.Plane("a00001", 42.9, -78.7), Sky.Plane("c00001", 43.7, -79.6), Sky.Plane("a00002", 39.1, -84.6)];
        Assert.Equal(["a00001", "c00001"], Hexes(await _rig.Feed.LookAsync(new Bbox(-80.5, 42.7, -78.5, 44), Cancel)));
        Assert.Equal(["a00002"], Hexes(await _rig.Feed.LookAsync(Cincinnati, Cancel)));
    }

    [Fact]
    public async Task A_search_goes_on_abroad_but_does_not_undo_what_SWIM_leaves_out()
    {
        _world = [Sky.Plane("400001", 51.5, -0.3, "BAW123")];
        Assert.True(await _rig.Feed.LookUpAsync(LookupKind.Callsign, "BAW123", Cancel));
        Assert.NotNull(_rig.Store.Find("400001"));

        _world = [Sky.Plane("a00003", 39.1, -84.6, "N1")];
        Assert.True(await _rig.Feed.LookUpAsync(LookupKind.Callsign, "N1", Cancel));
        Assert.Null(_rig.Store.Find("a00003"));

        // Known at home, so nobody else needs to hear about it.
        var before = _rig.Net.Urls.Count();
        _swim = [Sky.Plane("a00004", 39.1, -84.6, "AAL4")];
        Assert.True(await _rig.Feed.LookUpAsync(LookupKind.Callsign, "AAL4", Cancel));
        Assert.Equal(before + 1, _rig.Net.Urls.Count());
    }
}
