using System.Net;
using System.Text.Json;
using Planetime.Server.Liveries;

namespace Planetime.Server.Tests;

public sealed class LiveryTests
{
    private static readonly byte[] WebP = [.. "RIFF"u8, 20, 0, 0, 0, .. "WEBPVP8X"u8, 1, 2, 3, 4];
    private static readonly Uri PageUrl = new("https://everylivery.com/n3764d");
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Small = """<source media="(max-width:480px)" srcset="/img/n3764d-1280.webp?0a1b2c">""";

    /// <summary>A page with the same parts as theirs.</summary>
    internal static string Page(string painted = "Team USA livery.", string heading = "N3764D", string type = "fiche", string source = Small, string image = """<img class="grand" src="/img/n3764d.webp?0a1b2c" width="5344" height="1328" alt="">""") => $"""
        <!doctype html><html lang="en"><head><title>{heading}: an aircraft · Every livery</title></head><body><nav><a href="/explore">Explore</a></nav>
        <article class="{type}"><picture>{source}{image}</picture>
        <h1>{heading}</h1><div class="intitule"><p><a href="/airline">Delta Air Lines</a> · Boeing 737-800<br><span>{painted}</span></p></div></article>
        <article class="other"><h1>N0000X</h1></article></body></html>
        """;

    private static HttpResponseMessage Html(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "text/html") };

    private static TestApp App(string page, Func<HttpResponseMessage>? image = null, Dictionary<string, string>? settings = null)
    {
        var app = new TestApp(settings: settings);
        app.Liveries.Answer = request => request.RequestUri!.AbsolutePath == "/n3764d" ? Html(page) : image?.Invoke() ?? FakeNet.File(WebP, "image/webp");
        return app;
    }

    private static async Task<HttpResponseMessage> AskAsync(TestApp app, string path = "/api/v1/aircraft/a44cfd/livery")
    {
        var client = app.Client();
        (await client.GetAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", Cancel)).EnsureSuccessStatusCode();
        return await client.GetAsync(path, Cancel);
    }

    [Fact]
    public async Task A_special_livery_with_its_picture()
    {
        using var app = App(Page());
        // Nobody can have a picture fetched that this server hasn't found itself.
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app, "/api/v1/liveries/n3764d")).StatusCode);
        Assert.Empty(app.Liveries.Asked);

        var livery = await (await AskAsync(app)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Cancel);
        Assert.Equal(
            """{"name":"Team USA","special":true,"imageUrl":"/api/v1/liveries/n3764d","width":1280,"height":318,"credit":"everylivery.com","sourceUrl":"https://everylivery.com/n3764d"}""",
            livery.GetRawText());
        for (var i = 0; i < 2; i++)
        {
            var image = await AskAsync(app, "/api/v1/liveries/n3764d");
            Assert.Equal(("image/webp", TimeSpan.FromDays(7)), (image.Content.Headers.ContentType!.MediaType, image.Headers.CacheControl!.MaxAge));
            Assert.Equal(WebP, await image.Content.ReadAsByteArrayAsync(Cancel));
        }
        await AskAsync(app);
        Assert.Equal(["https://everylivery.com/n3764d", "https://everylivery.com/img/n3764d-1280.webp?0a1b2c"], app.Liveries.Urls);

        app.Clock.Pass(TimeSpan.FromDays(31));
        await AskAsync(app);
        Assert.Equal(3, app.Liveries.Asked.Count);
    }

    [Theory]
    [InlineData("Team USA livery.", "Team USA", true)]
    [InlineData("Star Wars &amp; <em>Friends</em>", "Star Wars & Friends", true)]
    [InlineData("Current livery.", null, false)]
    [InlineData("Current livery, 2021 World Champions emblem.", "2021 World Champions emblem", false)]
    [InlineData("Current, with winglets", "With winglets", false)]
    [InlineData("Previous livery.", "Previous livery", false)]
    [InlineData("Currents of the Sea livery.", "Currents of the Sea", true)]
    public void Its_name(string painted, string? name, bool special)
    {
        var livery = EveryLivery.Read(Page(painted), "N3764D", PageUrl, out var understood);
        Assert.Equal((true, name, special), (understood, livery!.Name, livery.Special));
    }

    [Fact]
    public void Without_a_small_picture_the_large_one_will_do()
    {
        var livery = EveryLivery.Read(Page(source: ""), "N3764D", PageUrl, out _)!;
        Assert.Equal(("https://everylivery.com/img/n3764d.webp?0a1b2c", 5344, 1328), (livery.ImageUrl, livery.Width, livery.Height));
    }

    public static TheoryData<string, string, bool> Useless => new()
    {
        { "not drawn yet", Page("<strong>Livery to be confirmed.</strong>", type: "fiche absent", source: "", image: """<img class="grand" src="/img/outline-a321neo.webp" width="1600" height="411">"""), true },
        { "painted over since", Page("<strong>It wears another one by now.</strong>"), true },
        { "somebody else's", Page(heading: "N3765D"), false },
        { "another host", Page(source: "", image: """<img class="grand" src="https://elsewhere.example.com/img/a.webp" width="1280" height="318">"""), false },
        { "another host in short", Page(source: "", image: """<img class="grand" src="//elsewhere.example.com/img/a.webp" width="1280" height="318">"""), false },
        { "another host for phones", Page(source: """<source srcset="//elsewhere.example.com/img/a-1280.webp">"""), false },
        { "another scheme", Page(source: "", image: """<img class="grand" src="http://everylivery.com/img/a.webp" width="1280" height="318">"""), false },
        { "not a picture's place", Page(source: "", image: """<img class="grand" src="/img/../admin" width="1280" height="318">"""), false },
        { "no size", Page(source: "", image: """<img class="grand" src="/img/a.webp">"""), false },
        { "no picture", Page(source: "", image: ""), false },
        { "another site by now", "<html><body><h1>Welcome</h1></body></html>", false },
        { "nothing", "", false },
    };

    [Theory]
    [MemberData(nameof(Useless))]
    public async Task A_page_that_is_no_use_is_like_none(string what, string page, bool understood)
    {
        Assert.NotEmpty(what);
        using var app = App(page);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app)).StatusCode);
        Assert.Equal(!understood, app.Logs.Text.Contains("Has the site changed?", StringComparison.Ordinal));
        Assert.DoesNotContain("n3764d", app.Logs.Text, StringComparison.OrdinalIgnoreCase);
        // That holds for a day.
        app.Clock.Pass(TimeSpan.FromHours(23));
        await AskAsync(app);
        Assert.Single(app.Liveries.Asked);
        app.Clock.Pass(TimeSpan.FromHours(2));
        await AskAsync(app);
        Assert.Equal(2, app.Liveries.Asked.Count);
    }

    [Fact]
    public async Task An_aircraft_they_do_not_have_is_remembered_and_trouble_is_not()
    {
        using var app = new TestApp();
        app.Liveries.Answer = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app)).StatusCode);
        await AskAsync(app);
        // The site gets a rest.
        Assert.Single(app.Liveries.Asked);
        app.Clock.Pass(TimeSpan.FromMinutes(6));
        app.Liveries.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        await AskAsync(app);
        app.Clock.Pass(TimeSpan.FromHours(12));
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app)).StatusCode);
        Assert.Equal(2, app.Liveries.Asked.Count);
        Assert.Contains("A livery could not be fetched: HTTP 502", app.Logs.Text);
    }

    [Theory]
    [InlineData("image/webp", "<script>alert(1)</script>")]
    [InlineData("text/html", "RIFF0000WEBPVP8X1234")]
    [InlineData("image/svg+xml", "<svg/>")]
    public async Task Only_a_picture_is_passed_on(string type, string body)
    {
        using var app = App(Page(), () => FakeNet.File(System.Text.Encoding.ASCII.GetBytes(body), type));
        (await AskAsync(app)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app, "/api/v1/liveries/n3764d")).StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/liveries/n9999z")]
    [InlineData("/api/v1/liveries/..%2Fsecret")]
    [InlineData("/api/v1/liveries/a.b")]
    [InlineData("/api/v1/aircraft/ffffff/livery")]
    public async Task Nothing_is_asked_for_what_is_not_in_sight(string path)
    {
        using var app = App(Page());
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(app, path)).StatusCode);
        Assert.Empty(app.Liveries.Asked);
    }

    [Fact]
    public async Task Two_people_who_open_the_same_aircraft_ask_once()
    {
        using var app = App(Page());
        await AskAsync(app, "/api/v1/info");
        app.Liveries.Hold = new TaskCompletionSource();
        var both = new[] { AskAsync(app), AskAsync(app) };
        await FeedRig.Until(() => app.Liveries.Asked.Count == 1);
        app.Liveries.Hold.SetResult();
        Assert.All(await Task.WhenAll(both), answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        Assert.Single(app.Liveries.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_can_be_switched_off(bool enabled)
    {
        using var app = App(Page(), settings: new() { ["Liveries:Enabled"] = enabled ? "true" : "false" });
        var info = await app.Client().GetStringAsync("/api/v1/info", Cancel);
        Assert.Contains($"\"liveries\":{(enabled ? "true" : "false")}", info);
        Assert.Equal(enabled, info.Contains("https://everylivery.com/", StringComparison.Ordinal));
        Assert.Equal(enabled ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await AskAsync(app)).StatusCode);
        Assert.Equal(enabled ? 1 : 0, app.Liveries.Asked.Count);
    }
}
