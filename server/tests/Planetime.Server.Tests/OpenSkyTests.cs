using System.Net;
using System.Text;
using System.Text.Json;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;

namespace Planetime.Server.Tests;

public sealed class OpenSkyTests
{
    private const string Plane = "/api/v1/aircraft/3c4b26";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static TestApp App(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string> { ["OpenSky:Enabled"] = "true" };
        foreach (var (key, value) in more) settings[key] = value;
        var app = new TestApp(settings: settings);
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c4b26", 50, 8, "DLH1")]);
        app.OpenSky.Answer = _ => Past(app, (50, 5, 10_668), (45, 2, null));
        return app;
    }

    /// <summary>What they say, with each place so many minutes ago.</summary>
    private static HttpResponseMessage Past(TestApp app, params (double Ago, double Lon, int? Meters)[] path) => FakeNet.Json(JsonSerializer.Serialize(new
    {
        icao24 = "3c4b26",
        callsign = "DLH1    ",
        startTime = 1.798846216E9,
        path = path.OrderByDescending(point => point.Ago).Select(point => new object?[] { app.Clock.Ms / 1000 - (long)(point.Ago * 60), 50, point.Lon, point.Meters, 90, point.Meters is null }),
    }));

    private static async Task<JsonElement> Open(TestApp app, string bbox = "7,49,9,51")
    {
        var client = app.Client();
        (await client.GetAsync($"/api/v1/aircraft?bbox={bbox}", Cancel)).EnsureSuccessStatusCode();
        return await client.GetFromJsonAsync<JsonElement>(Plane, Cancel);
    }

    private static double[] Lons(JsonElement detail) => [.. detail.GetProperty("trail").EnumerateArray().Select(point => point[0].GetDouble())];

    private static async Task<JsonElement> OpenTwice(TestApp app, string bbox = "7,49,9,51")
    {
        await Open(app, bbox);
        await FeedRig.Until(() => app.OpenSky.Asked.Count > 0);
        for (var i = 0; ; i++)
        {
            var detail = await Open(app, bbox);
            if (Lons(detail).Length > 1 || i == 20) return detail;
            await Task.Delay(20, Cancel);
        }
    }

    [Fact]
    public async Task A_flight_seen_in_the_middle_gets_its_beginning_and_is_asked_about_once()
    {
        using var app = App();
        app.OpenSky.Answer = _ => Past(app, (50, 2, null), (45, 3, 5_000), (30, 5, 10_668));
        app.OpenSky.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await Open(app);
        // Nobody waits for it, and the app comes back soon.
        Assert.Equal([8], Lons(first));
        Assert.Equal(1500, first.GetProperty("refreshAfterMs").GetInt64());
        app.OpenSky.Hold.SetResult();

        var whole = await OpenTwice(app);
        Assert.Equal([2, 3, 5, 8], Lons(whole));
        Assert.Equal([null, 16_400, 35_000, 35_000], whole.GetProperty("trail").EnumerateArray().Select(point => point[2].ValueKind is JsonValueKind.Null ? (int?)null : point[2].GetInt32()));
        Assert.True(whole.GetProperty("refreshAfterMs").GetInt64() > 1500);
        for (var i = 0; i < 3; i++) await Open(app);
        Assert.Equal(["https://opensky-network.org/api/tracks/all?icao24=3c4b26&time=0"], app.OpenSky.Urls);
        Assert.Contains("OpenSky", await app.Client().GetStringAsync("/api/v1/info", Cancel));
    }

    [Fact]
    public async Task It_is_not_asked_unless_somebody_wants_it()
    {
        using var app = new TestApp();
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c4b26", 50, 8, "DLH1")]);
        await Open(app);
        await Task.Delay(100, Cancel);
        Assert.Empty(app.OpenSky.Asked);
        Assert.DoesNotContain("OpenSky", await app.Client().GetStringAsync("/api/v1/info", Cancel));
    }

    [Fact]
    public async Task Whoever_was_seen_climbing_out_needs_no_past()
    {
        using var app = App();
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c4b26", 50, 8, "DLH1", altitude: 3000)]);
        await Open(app);
        await Task.Delay(100, Cancel);
        Assert.Empty(app.OpenSky.Asked);
    }

    private static TestApp WithSwim(double lat, double lon)
    {
        var app = App(("Swim:Url", "http://swim.example.com:8090"), ("Swim:Only", "false"));
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c4b26", lat, lon, "DLH1")]);
        return app;
    }

    [Theory]
    [InlineData(50, -79, true)] // Over Canada, and our own service has its plan.
    [InlineData(40, -90, false)] // Over Illinois, where our own service says who is there.
    public async Task It_is_not_asked_about_what_our_own_service_knows(double lat, double lon, bool filed)
    {
        using var app = WithSwim(lat, lon);
        if (filed) app.Swim.Answer = _ => FakeNet.Json("""{"plan":{"status":"en-route","origin":"KDFW","destination":"CYYZ"},"trail":[]}""");
        var shown = Lons(await Open(app, FormattableString.Invariant($"{lon - 1},{lat - 1},{lon + 1},{lat + 1}")));
        Assert.Equal([lon], shown);
        await Task.Delay(100, Cancel);
        Assert.Empty(app.OpenSky.Asked);
    }

    /// <summary>A gate, like those in <see cref="BlockedTests"/>: what our own service leaves out over its area, this must not tell.</summary>
    [Fact]
    public async Task What_our_own_service_does_not_show_stays_hidden()
    {
        using var app = WithSwim(50, -79);
        app.OpenSky.Answer = _ => FakeNet.Json(JsonSerializer.Serialize(new
        {
            icao24 = "3c4b26", callsign = "DLH1",
            path = new object[][] { [app.Clock.Ms / 1000 - 9000, 35, -95, 10_668, 45, false], [app.Clock.Ms / 1000 - 7000, 40, -90, 10_668, 45, false], [app.Clock.Ms / 1000 - 600, 49.5, -78, 10_668, 300, false] },
        }));
        var shown = Lons(await OpenTwice(app, "-80,49.5,-78.5,50.5"));
        Assert.Equal([-78, -79], shown);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 3600)]
    [InlineData(HttpStatusCode.InternalServerError, 300)]
    public async Task Trouble_is_a_reason_to_leave_it_alone(HttpStatusCode status, int seconds)
    {
        using var app = App();
        app.OpenSky.Answer = _ =>
        {
            var response = new HttpResponseMessage(status);
            if (status is HttpStatusCode.TooManyRequests) response.Headers.TryAddWithoutValidation("X-Rate-Limit-Retry-After-Seconds", "3600");
            return response;
        };
        await Open(app);
        await FeedRig.Until(() => app.Logs.Text.Contains("OpenSky is left alone", StringComparison.Ordinal));
        Assert.DoesNotContain("3c4b26", app.Logs.Text);
        app.Clock.Pass(seconds - 5);
        await Open(app);
        await Task.Delay(100, Cancel);
        Assert.Single(app.OpenSky.Asked);

        app.Clock.Pass(10);
        app.OpenSky.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        await Open(app);
        await FeedRig.Until(() => app.OpenSky.Asked.Count == 2);
        // They don't know it, and won't a minute later either.
        await Task.Delay(100, Cancel);
        await Open(app);
        await Task.Delay(100, Cancel);
        Assert.Equal(2, app.OpenSky.Asked.Count);
    }

    [Theory]
    [InlineData("""{"icao24":"3c4b26","callsign":"DLH1 ","path":[[100,50,2,null,null,false],[100,50,2,1,1,false],[90,50,2,1,1,false],[200,null,2,1,1,false],[300,91,2,1,1,false],[400,50,3,10363,321,false],[9999,50,3,1,1,false]]}""", 2)]
    [InlineData("""{"icao24":"3c4b26","callsign":"DLH1","path":[[100,50,1,9000,90,false],[200,50,2,0,90,true],[300,50,2.1,0,90,true],[400,50,3,10363,90,false]]}""", 2)]
    [InlineData("""{"icao24":"3c4b26","callsign":null,"path":[[100,50,2,null,null,false,"more"]]}""", 1)]
    [InlineData("""{"icao24":"3c4b26","callsign":"DLH2","path":[[100,50,2,1,1,false]]}""", 0)]
    [InlineData("""{"icao24":"3c4b27","callsign":"DLH1","path":[[100,50,2,1,1,false]]}""", 0)]
    [InlineData("""{"icao24":"3c4b26","callsign":"DLH1","path":null}""", 0)]
    [InlineData("null", 0)]
    public void Only_what_makes_sense_is_read(string json, int points)
    {
        var read = OpenSky.Read(Encoding.UTF8.GetBytes(json), "3c4b26", "DLH1", 1_000_000);
        Assert.Equal(points, read.Count);
        if (points == 2) Assert.Equal(new TrailPoint(3, 50, 34_000, 400_000), read[1]);
    }

    [Theory]
    // They leave out what is straight and level.
    [InlineData(15, 35_000, 35_000, 2)]
    [InlineData(9, 35_000, 35_200, 1)]
    // Nothing is left out here, and there nobody saw it.
    [InlineData(4, 35_000, 35_000, 0)]
    [InlineData(40, 35_000, 35_000, 0)]
    [InlineData(15, 20_000, 35_000, 0)]
    [InlineData(15, null, 35_000, 0)]
    public void Long_straight_parts_are_filled_in(int minutes, int? from, int to, int more)
    {
        var filled = OpenSky.Fill([new(0, 50, from, 0), new(minutes / 8.0, 50, to, minutes * 60_000)]);
        Assert.Equal(more + 2, filled.Count);
        for (var i = 1; i < filled.Count; i++)
        {
            Assert.Equal(minutes * 60_000.0 / (more + 1), filled[i].At - filled[i - 1].At, 1.0);
            Assert.Equal(minutes / 8.0 / (more + 1), filled[i].Lon - filled[i - 1].Lon, 0.01);
            Assert.Equal(50, filled[i].Lat, 0.02);
        }
        Assert.Empty(OpenSky.Fill([]));
    }
}
