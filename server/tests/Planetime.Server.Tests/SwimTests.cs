using System.Net;
using System.Text.Json;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Swim;

namespace Planetime.Server.Tests;

/// <summary>Against the answers that the service in swim/ is tested to give.</summary>
public sealed class SwimTests
{
    private const string Url = "http://swim.example.com:8090";
    private const string OffHatteras = "/api/v1/aircraft?bbox=-76,34.5,-74,36";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static async Task<JsonElement> Get(TestApp app, string path) => JsonDocument.Parse(await app.Client().GetStringAsync(path, Cancel)).RootElement;
    private static string Agreed(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "swim", name + ".json"));

    private static TestApp App(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string> { ["Swim:Url"] = Url };
        foreach (var (key, value) in more) settings[key] = value;
        var app = new TestApp(settings: settings);
        app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(JsonDocument.Parse(Agreed("status")).RootElement.GetProperty("now").GetInt64());
        app.Feed.Answer = _ => FakeNet.Json(Agreed("point"));
        app.Swim.Answer = request => request.RequestUri!.AbsolutePath == "/v1/flight/AAL1" ? FakeNet.Json(Agreed("flight")) : new HttpResponseMessage(HttpStatusCode.NotFound);
        return app;
    }

    [Fact]
    public async Task The_sky_comes_from_it_and_from_nobody_else()
    {
        using var app = App();
        var body = await Get(app, OffHatteras);
        Assert.Equal("""{"state":"live","source":"SWIM","ageMs":0,"remainingToday":null,"limitToday":null}""", body.GetProperty("feed").GetRawText());
        Assert.Equal(5000, body.GetProperty("refreshAfterMs").GetInt64());
        var aircraft = Assert.Single(body.GetProperty("aircraft").EnumerateArray());
        Assert.Equal(("a00001", "AAL1", "N1", "CRJ9", 36000), (
            aircraft.GetProperty("hex").GetString(), aircraft.GetProperty("callsign").GetString(), aircraft.GetProperty("registration").GetString(),
            aircraft.GetProperty("typeCode").GetString(), aircraft.GetProperty("altitude").GetInt32()));
        Assert.StartsWith(Url + "/v2/point/", Assert.Single(app.Feed.Urls));
    }

    [Fact]
    public async Task A_flight_has_its_plan_and_where_it_has_been()
    {
        using var app = App();
        await Get(app, OffHatteras);
        var body = await Get(app, "/api/v1/aircraft/a00001");

        var flight = body.GetProperty("flight");
        Assert.Equal(("BOS", "MIA", "filed"), (flight.GetProperty("origin").GetProperty("iata").GetString(), flight.GetProperty("destination").GetProperty("iata").GetString(), flight.GetProperty("routeConfidence").GetString()));
        var plan = body.GetProperty("plan");
        Assert.Equal(("SWIM", "En route", 36000), (plan.GetProperty("source").GetString(), plan.GetProperty("status").GetString(), plan.GetProperty("filedAltitude").GetInt32()));
        Assert.Equal(1893549557354, plan.GetProperty("departure").GetProperty("actual").GetInt64());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("arrival").GetProperty("actual").ValueKind);
        Assert.StartsWith("KBOS..ABCDE", plan.GetProperty("filedRoute").GetString());
        Assert.Equal("[-74.9878,35.2574,36000,1893553397000]", body.GetProperty("trail")[0].GetRawText());

        Assert.Equal(["source", "status", "departure", "arrival", "filedRoute", "filedAltitude"], plan.EnumerateObject().Select(property => property.Name));
        Assert.Equal(["scheduled", "estimated", "actual"], plan.GetProperty("departure").EnumerateObject().Select(property => property.Name));
        Assert.Empty(app.Routes.Asked);
    }

    [Fact]
    public async Task Without_it_a_flight_has_no_plan_and_nothing_else_is_missing()
    {
        using var app = App();
        app.Swim.Answer = _ => throw new HttpRequestException("connection refused");
        await Get(app, OffHatteras);
        var body = await Get(app, "/api/v1/aircraft/a00001");
        Assert.Equal(JsonValueKind.Null, body.GetProperty("plan").ValueKind);
        Assert.Equal("AA1", body.GetProperty("flight").GetProperty("number").GetString());
        Assert.DoesNotContain("AAL1", app.Logs.Text);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"plan":null,"trail":null}""")]
    [InlineData("""{"plan":{"status":"lost"},"trail":[[1],[null,2,3,4],[]]}""")]
    public async Task An_odd_answer_is_not_a_fault(string answer)
    {
        using var app = App();
        app.Swim.Answer = _ => FakeNet.Json(answer);
        await Get(app, OffHatteras);
        Assert.Equal("AA1", (await Get(app, "/api/v1/aircraft/a00001")).GetProperty("flight").GetProperty("number").GetString());
    }

    [Fact]
    public async Task Others_may_stand_in_for_it()
    {
        using var app = App(("Swim:Only", "false"));
        app.Feed.Answer = request => request.RequestUri!.Host == "swim.example.com"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Sky.Answer(app.Clock.Ms, 400, 500, Sky.Plane("a00001", 35.2, -75));
        var body = await Get(app, OffHatteras);
        Assert.Equal(("live", "adsb.lol"), (body.GetProperty("feed").GetProperty("state").GetString(), body.GetProperty("feed").GetProperty("source").GetString()));
        Assert.Single(body.GetProperty("aircraft").EnumerateArray());
    }

    [Fact]
    public async Task People_are_told_where_it_comes_from()
    {
        using var app = App();
        var info = await Get(app, "/api/v1/info");
        Assert.True(info.GetProperty("features").GetProperty("flightPlans").GetBoolean());
        var names = info.GetProperty("attribution").EnumerateArray().Select(entry => entry.GetProperty("text").GetString()).ToList();
        Assert.Contains("SWIM", names);
        Assert.DoesNotContain("adsb.lol", names);
    }

    [Fact]
    public void Without_an_address_nothing_changes()
    {
        var (feeds, routes) = (new FeedsOptions(), new RoutesOptions());
        Assert.Same(feeds, new SwimOptions().Lead(feeds));
        Assert.Same(routes, new SwimOptions().Lead(routes));
        Assert.Throws<InvalidOperationException>(() => new SwimOptions { Url = "planetime-swim:8090" }.Lead(feeds));
    }

    [Fact]
    public async Task Its_counters_can_be_read()
    {
        using var app = App();
        app.Swim.Answer = _ => FakeNet.Json(Agreed("status"));
        var client = (SwimClient)app.Services.GetService(typeof(SwimClient))!;
        var status = await client.StatusAsync(Cancel);
        Assert.Equal((3, 7, 32246), (status!.Aircraft, status.Feeds["sfdps"].Messages, status.Feeds["sfdps"].Bytes));
        Assert.Equal(12_000, status.Now - status.Feeds["sfdps"].LastAt);
        Assert.Equal(Url + "/v1/status", Assert.Single(app.Swim.Urls));
    }
}
