using System.Net;
using System.Text.Json;

namespace Planetime.Server.Tests;

/// <summary>The contract in docs/API.md, asked over HTTP.</summary>
public sealed class ApiTests
{
    private const string Cincinnati = "/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static async Task<JsonElement> Get(TestApp app, string path) => JsonDocument.Parse(await app.Client().GetStringAsync(path, Cancel)).RootElement;
    private static IEnumerable<string> Names(JsonElement element) => element.EnumerateObject().Select(property => property.Name);

    [Fact]
    public async Task The_sky_in_a_box()
    {
        using var app = new TestApp();
        var body = await Get(app, Cincinnati);
        Assert.Equal(["now", "refreshAfterMs", "feed", "truncated", "aircraft"], Names(body));
        Assert.Equal("""{"state":"live","source":"adsb.lol","ageMs":0,"remainingToday":400,"limitToday":500}""", body.GetProperty("feed").GetRawText());
        Assert.Equal(8000, body.GetProperty("refreshAfterMs").GetInt64());
        Assert.Equal(
            $$"""{"hex":"a44cfd","callsign":"DAL2824","registration":"N3764D","typeCode":"B738","shape":"jet","lat":39.2234,"lon":-84.6012,"track":231,"altitude":2725,"onGround":false,"speed":169,"verticalRate":-704,"positionAt":{{app.Clock.Ms - 247}},"emergency":null,"military":false}""",
            Assert.Single(body.GetProperty("aircraft").EnumerateArray()).GetRawText());
        Assert.StartsWith("https://api.adsb.lol/v2/point/", Assert.Single(app.Feed.Urls));
    }

    [Fact]
    public async Task A_crowded_sky_keeps_the_highest()
    {
        using var app = new TestApp();
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, 400, 500, [.. Enumerable.Range(0, 1600).Select(i => Sky.Plane($"{i:x6}", 39 + i * 0.0001, -84.6, altitude: 1000 + i))]);
        var body = await Get(app, Cincinnati);
        Assert.True(body.GetProperty("truncated").GetBoolean());
        var altitudes = body.GetProperty("aircraft").EnumerateArray().Select(aircraft => aircraft.GetProperty("altitude").GetInt32()).ToList();
        Assert.Equal((1500, 2599, 1100), (altitudes.Count, altitudes[0], altitudes[^1]));
    }

    [Fact]
    public async Task One_aircraft_with_everything_known_about_it()
    {
        using var app = new TestApp();
        app.Routes.Answer = _ => FakeNet.Json(RoutesTests.Delta2824);
        await Get(app, Cincinnati);
        var body = await Get(app, "/api/v1/aircraft/a44cfd");
        Assert.Equal(["now", "refreshAfterMs", "feed", "aircraft", "flight", "airframe", "trail", "progress", "plan"], Names(body));

        var flight = body.GetProperty("flight");
        Assert.Equal("""{"icao":"DAL","iata":"DL","name":"Delta Air Lines","logoUrl":"/api/v1/airlines/DAL/logo"}""", flight.GetProperty("airline").GetRawText());
        Assert.Equal(("MCO", "CVG", "likely"), (flight.GetProperty("origin").GetProperty("iata").GetString(), flight.GetProperty("destination").GetProperty("iata").GetString(), flight.GetProperty("routeConfidence").GetString()));
        Assert.Equal("""{"typeCode":"B738","manufacturer":"Boeing","model":"737-800","name":"Boeing 737-800","kind":"Airliner","registration":"N3764D","country":"United States"}""", body.GetProperty("airframe").GetRawText());
        Assert.Equal($"[[-84.6012,39.2234,2725,{app.Clock.Ms - 247}]]", body.GetProperty("trail").GetRawText());
        Assert.InRange(body.GetProperty("progress").GetProperty("remainingNm").GetInt32(), 10, 12);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("plan").ValueKind);
        // The sheet lives off the map's own request.
        Assert.Single(app.Feed.Asked);
    }

    [Fact]
    public async Task A_settled_route_survives_a_go_around()
    {
        using var app = new TestApp();
        app.Routes.Answer = _ => FakeNet.Json(RoutesTests.Delta2824);
        await Get(app, Cincinnati);
        await Get(app, "/api/v1/aircraft/a44cfd");

        app.Clock.Pass(30);
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, 400, 500, Sky.Delta2824.Replace("\"baro_rate\":-704", "\"baro_rate\":2600").Replace("39.223400", "39.203400"));
        var flight = (await Get(app, "/api/v1/aircraft/a44cfd")).GetProperty("flight");
        Assert.Equal(("CVG", "likely"), (flight.GetProperty("destination").GetProperty("iata").GetString(), flight.GetProperty("routeConfidence").GetString()));
    }

    [Fact]
    public async Task A_source_of_routes_that_is_down_costs_only_the_route()
    {
        using var app = new TestApp();
        app.Routes.Answer = _ => throw new HttpRequestException("no route to host");
        await Get(app, Cincinnati);
        var body = await Get(app, "/api/v1/aircraft/a44cfd");
        Assert.Equal("DL2824", body.GetProperty("flight").GetProperty("number").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("flight").GetProperty("origin").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("progress").ValueKind);
    }

    [Fact]
    public async Task A_filed_plan_wins_and_a_failing_one_changes_nothing()
    {
        using var app = new TestApp(settings: new() { ["AeroApi:ApiKey"] = "test-key-1234" });
        app.Routes.Answer = _ => FakeNet.Json(RoutesTests.Delta2824);
        app.Aero.Answer = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        await Get(app, Cincinnati);
        var body = await Get(app, "/api/v1/aircraft/a44cfd");
        Assert.Equal(JsonValueKind.Null, body.GetProperty("plan").ValueKind);
        Assert.Equal("likely", body.GetProperty("flight").GetProperty("routeConfidence").GetString());

        app.Clock.Pass(TimeSpan.FromMinutes(31));
        app.Aero.Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/track", StringComparison.Ordinal)
            ? FakeNet.Json("""{"positions":[{"altitude":10,"latitude":29,"longitude":-81.4,"timestamp":"2027-01-01T17:00:00Z"}]}""")
            : FakeNet.Json("""{"flights":[{"fa_flight_id":"x","registration":"N3764D","cancelled":false,"status":"En Route / On Time","origin":{"code_icao":"KTPA"},"destination":{"code_icao":"KCVG"},"actual_off":"2027-01-01T17:00:00Z","actual_on":null,"filed_altitude":360}]}""");
        await Get(app, Cincinnati);
        body = await Get(app, "/api/v1/aircraft/a44cfd");
        Assert.Equal(("TPA", "filed"), (body.GetProperty("flight").GetProperty("origin").GetProperty("iata").GetString(), body.GetProperty("flight").GetProperty("routeConfidence").GetString()));
        Assert.Equal(36_000, body.GetProperty("plan").GetProperty("filedAltitude").GetInt32());
        Assert.Equal(["source", "status", "departure", "arrival", "filedRoute", "filedAltitude", "codeshares"], Names(body.GetProperty("plan")));
        // Their track from takeoff, then ours.
        var trail = body.GetProperty("trail").EnumerateArray().ToList();
        Assert.Equal((-81.4, -84.6012), (trail[0][0].GetDouble(), trail[^1][0].GetDouble()));
        Assert.DoesNotContain("test-key-1234", app.Logs.Text);
    }

    [Fact]
    public async Task An_aircraft_not_seen_for_ten_minutes_is_gone()
    {
        using var app = new TestApp();
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/v1/aircraft/a44cfd", Cancel)).StatusCode);
        Assert.Empty(app.Feed.Asked);
        await Get(app, Cincinnati);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/api/v1/aircraft/A44CFD", Cancel)).StatusCode);
        app.Clock.Pass(601);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/v1/aircraft/a44cfd", Cancel)).StatusCode);
    }

    [Fact]
    public async Task Search_asks_upstream_only_for_what_is_not_known()
    {
        using var app = new TestApp();
        await Get(app, Cincinnati);
        foreach (var typed in new[] { "DL2824", "delta 2824", "DAL2824", "N3764D", "a44cfd" })
        {
            var hit = Assert.Single((await Get(app, $"/api/v1/search?q={Uri.EscapeDataString(typed)}")).GetProperty("aircraft").EnumerateArray());
            Assert.Equal(("DL2824", "Delta Air Lines · 737-800"), (hit.GetProperty("title").GetString(), hit.GetProperty("subtitle").GetString()));
        }
        Assert.Single(app.Feed.Asked);

        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, 399, 500, Sky.Plane("aaaaaa", 50, 8, "DLH400"));
        Assert.Equal("LH400", (await Get(app, "/api/v1/search?q=LH400")).GetProperty("aircraft")[0].GetProperty("title").GetString());
        Assert.Equal("https://api.adsb.lol/v2/callsign/DLH400", app.Feed.Urls[1]);

        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, 399, 500, Sky.Plane("bbbbbb", 50, 8, "KFS171").Replace("B738", "LJ45"));
        Assert.Equal("Kalitta Charters · Learjet 45", (await Get(app, "/api/v1/search?q=KFS171")).GetProperty("aircraft")[0].GetProperty("subtitle").GetString());

        // Words are not worth a request.
        var city = await Get(app, "/api/v1/search?q=cincinnati");
        Assert.Contains(city.GetProperty("airports").EnumerateArray(), airport => airport.GetProperty("iata").GetString() == "CVG");
        Assert.Equal(3, app.Feed.Asked.Count);
    }

    [Theory]
    [InlineData("/api/v1/aircraft")]
    [InlineData("/api/v1/aircraft?bbox=1,2,3")]
    [InlineData("/api/v1/search")]
    [InlineData("/api/v1/search?q=a")]
    [InlineData("/api/v1/search?q=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Bad_questions_get_a_400_in_problem_json(string path)
    {
        using var app = new TestApp();
        var response = await app.Client().GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Where_somebody_looks_is_not_logged_or_kept()
    {
        using var app = new TestApp();
        var response = await app.Client().GetAsync(Cincinnati, Cancel);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        await Get(app, "/api/v1/search?q=N3764D");
        Assert.Contains("GET /api/v1/aircraft 200", app.Logs.Text);
        Assert.DoesNotContain("-85.2", app.Logs.Text);
        Assert.DoesNotContain("q=", app.Logs.Text);
        Assert.DoesNotContain("/point/", app.Logs.Text);
    }

    [Fact]
    public async Task Addresses_in_answers_follow_the_proxy_or_the_configuration()
    {
        using var app = new TestApp();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/info");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "radar.example.com");
        Assert.Contains("https://radar.example.com/map/style/dark.json", await (await app.Client().SendAsync(request, Cancel)).Content.ReadAsStringAsync(Cancel));

        using var named = new TestApp(settings: new() { ["Server:PublicUrl"] = "https://planes.example.com/" });
        Assert.Contains("https://planes.example.com/map/style/dark.json", await named.Client().GetStringAsync("/api/v1/info", Cancel));
    }

    [Fact]
    public async Task Health_and_readiness()
    {
        using var app = new TestApp(oidc: true);
        Assert.Equal("""{"status":"ok","version":"0.1.0"}""", await app.Client().GetStringAsync("/healthz", Cancel));
        Assert.Equal("""{"status":"ready"}""", await app.Client().GetStringAsync("/readyz", Cancel));

        // A data directory that cannot be one.
        var file = Path.GetTempFileName();
        using var broken = new TestApp(dataDir: file);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await broken.Client().GetAsync("/readyz", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await broken.Client().GetAsync("/healthz", Cancel)).StatusCode);
        File.Delete(file);
    }

    [Fact]
    public async Task Something_that_runs_wild_is_slowed_down()
    {
        using var app = new TestApp();
        var client = app.Client();
        List<HttpStatusCode> answers = [];
        for (var i = 0; i < 1200 && !answers.Contains(HttpStatusCode.TooManyRequests); i++) answers.Add((await client.GetAsync("/api/v1/info", Cancel)).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, answers);
        Assert.True(answers.Count > 500);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz", Cancel)).StatusCode);
    }

    [Fact]
    public async Task The_sources_are_told_what_this_is_and_nothing_about_who()
    {
        using var app = new TestApp();
        await Get(app, Cincinnati);
        Assert.Equal("Planetime/0.1 (self-hosted flight viewer)", app.Feed.Asked[0].Headers.UserAgent.ToString());
        Assert.Equal(["User-Agent"], app.Feed.Asked[0].Headers.Select(header => header.Key));

        using var named = new TestApp(settings: new() { ["Server:Contact"] = "https://planes.example.com" });
        await Get(named, Cincinnati);
        Assert.Equal("Planetime/0.1 (self-hosted flight viewer; https://planes.example.com)", string.Join(" ", named.Feed.Asked[0].Headers.GetValues("User-Agent")));
    }
}

public sealed class ReplayTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_simulated_sky_has_everything_the_app_needs_to_show()
    {
        using var app = new TestApp(environment: "Development", settings: new() { ["PLANETIME_REPLAY"] = "1" });
        app.Routes.Answer = _ => FakeNet.Json(RoutesTests.Delta2824);
        var sky = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/aircraft?bbox=-90,35,-79,43", Cancel)).RootElement;
        Assert.Equal("live", sky.GetProperty("feed").GetProperty("state").GetString());
        Assert.True(sky.GetProperty("aircraft").GetArrayLength() >= 150);
        // All of them from the first answer on: none may blink as its path starts over.
        app.Clock.Pass(8);
        var later = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/aircraft?bbox=-90,35,-79,43", Cancel)).RootElement;
        Assert.InRange(later.GetProperty("aircraft").GetArrayLength() - sky.GetProperty("aircraft").GetArrayLength(), -5, 5);

        var delta = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/aircraft/a44cfd", Cancel)).RootElement;
        Assert.Equal(("DAL2824", "N3764D", "B738"), (Text(delta, "callsign"), Text(delta, "registration"), Text(delta, "typeCode")));
        Assert.Equal("MCO", delta.GetProperty("flight").GetProperty("origin").GetProperty("iata").GetString());
        Assert.True(delta.GetProperty("trail").GetArrayLength() > 50);

        static string? Text(JsonElement body, string name) => body.GetProperty("aircraft").GetProperty(name).GetString();
    }

    [Theory]
    [InlineData("slowed", "slowed")]
    [InlineData("exhausted", "exhausted")]
    [InlineData("down", "down")]
    public async Task Each_state_of_the_feed_can_be_looked_at(string mode, string state)
    {
        using var app = new TestApp(environment: "Development", settings: new() { ["PLANETIME_REPLAY"] = mode });
        // A source that runs dry or fails does so after the first answer.
        for (var i = 0; i < 20; i++)
        {
            var feed = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", Cancel)).RootElement.GetProperty("feed");
            if (feed.GetProperty("state").GetString() == state) return;
            app.Clock.Pass(60);
        }
        Assert.Fail($"The feed never became {state}.");
    }

    [Fact]
    public void It_is_for_development_only()
    {
        using var app = new TestApp(settings: new() { ["PLANETIME_REPLAY"] = "1" });
        Assert.Contains("development only", Assert.ThrowsAny<InvalidOperationException>(() => app.Client()).Message);
    }
}
