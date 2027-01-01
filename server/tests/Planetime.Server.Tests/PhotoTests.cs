using System.Net;
using System.Text.Json;
using Planetime.Server.Photos;

namespace Planetime.Server.Tests;

public sealed class PhotoTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

    private static object Page(long id, string title, int width = 3000, int height = 2000, string license = "cc-by-4.0", string mime = "image/jpeg", string description = "") => new
    {
        pageid = id, ns = 6, title,
        imageinfo = new[]
        {
            new
            {
                size = 1, width, height, mime,
                thumburl = $"https://upload.wikimedia.org/thumb/{id}.jpg", thumbwidth = 1280, thumbheight = 1280 * height / width,
                url = $"https://upload.wikimedia.org/{id}.jpg", descriptionurl = $"https://commons.wikimedia.org/wiki/{id}",
                extmetadata = new
                {
                    Artist = new { value = "<a href=\"//commons.wikimedia.org/wiki/User:Someone\" title=\"x\">A. Photographer</a><style>.a{}</style> &amp; friends" },
                    License = new { value = license }, LicenseShortName = new { value = "CC BY 4.0" },
                    LicenseUrl = new { value = "https://creativecommons.org/licenses/by/4.0" }, ImageDescription = new { value = description },
                },
            },
        },
    };

    private static HttpResponseMessage Found(params object[] pages) => FakeNet.Json(JsonSerializer.Serialize(new { batchcomplete = true, query = new { pages } }));

    private static async Task<JsonElement?> Photo(TestApp app)
    {
        var client = app.Client();
        (await client.GetAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var response = await client.GetAsync("/api/v1/aircraft/a44cfd/photo", TestContext.Current.CancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_photo_is_of_this_airframe_landscape_and_free()
    {
        using var app = new TestApp();
        app.Commons.Answer = _ => Found(
            Page(1, "File:Delta N3764 at ATL.jpg"),
            Page(2, "File:N3764DX.jpg"),
            Page(3, "File:N3764D portrait.jpg", width: 2000, height: 3000),
            Page(4, "File:N3764D not free.jpg", license: "cc-by-nc-2.0"),
            Page(5, "File:N3764D drawing.png", mime: "image/png"),
            Page(6, "File:Cockpit of N3764D.jpg"),
            Page(7, "File:Delta 737 at CVG.jpg", description: "A Boeing 737-800, <b>N3764D</b>, landing"),
            Page(8, "File:N3764D Delta 737-800 CVG.jpg"));
        var photo = (await Photo(app))!.Value;
        Assert.Equal("/api/v1/photos/8", photo.GetProperty("imageUrl").GetString());
        Assert.Equal("A. Photographer & friends", photo.GetProperty("author").GetString());
        Assert.Equal(("CC BY 4.0", "https://creativecommons.org/licenses/by/4.0"), (photo.GetProperty("license").GetString(), photo.GetProperty("licenseUrl").GetString()));
        Assert.Equal((1280, 853), (photo.GetProperty("width").GetInt32(), photo.GetProperty("height").GetInt32()));
        Assert.Contains("gsrsearch=%22N3764D%22", app.Commons.Urls[0]);
        Assert.Contains("gsrnamespace=6", app.Commons.Urls[0]);
    }

    [Fact]
    public async Task No_photo_is_a_404_that_is_remembered()
    {
        using var app = new TestApp();
        app.Commons.Answer = _ => Found();
        Assert.Null(await Photo(app));
        Assert.Null(await Photo(app));
        Assert.Single(app.Commons.Asked);
    }

    [Fact]
    public async Task When_search_is_busy_the_airframes_own_category_is_tried()
    {
        using var app = new TestApp();
        app.Commons.Answer = request => request.RequestUri!.Query.Contains("generator=search", StringComparison.Ordinal)
            ? FakeNet.Json("""{"error":{"code":"cirrussearch-too-busy-error","info":"Search is currently too busy."}}""")
            : Found(Page(9, "File:Delta at the gate.jpg"));
        Assert.Equal("/api/v1/photos/9", (await Photo(app))!.Value.GetProperty("imageUrl").GetString());
    }

    [Fact]
    public async Task Commons_being_down_is_not_the_same_as_no_photo()
    {
        using var app = new TestApp();
        app.Commons.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await app.Client().GetAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await app.Client().GetAsync("/api/v1/aircraft/a44cfd/photo", TestContext.Current.CancellationToken)).StatusCode);
        app.Clock.Pass(61);
        app.Commons.Answer = _ => Found(Page(8, "File:N3764D.jpg"));
        Assert.NotNull(await Photo(app));
    }

    [Fact]
    public async Task Images_come_from_disk_after_the_first_time_and_only_for_ids_handed_out_here()
    {
        using var app = new TestApp();
        app.Commons.Answer = request => request.RequestUri!.Host == "upload.wikimedia.org" ? FakeNet.File(Jpeg, "image/jpeg") : Found(Page(8, "File:N3764D.jpg"));
        var client = app.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/photos/8", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Empty(app.Commons.Asked);

        await Photo(app);
        for (var i = 0; i < 2; i++)
        {
            var image = await client.GetAsync("/api/v1/photos/8", TestContext.Current.CancellationToken);
            Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Jpeg, await image.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            Assert.Equal("private, max-age=2592000", string.Join(", ", image.Headers.GetValues("Cache-Control").Select(value => value.Replace("max-age=2592000, private", "private, max-age=2592000"))));
        }
        Assert.Single(app.Commons.Urls, url => url.Contains("upload.wikimedia.org"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/photos/7", TestContext.Current.CancellationToken)).StatusCode);

        // A new server on the same disk still knows it.
        using var again = new TestApp(dataDir: app.DataDir);
        Assert.Equal(HttpStatusCode.OK, (await again.Client().GetAsync("/api/v1/photos/8", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Empty(again.Commons.Asked);
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("text/html")]
    public async Task Something_that_is_not_a_JPEG_is_not_passed_on(string type)
    {
        using var app = new TestApp();
        app.Commons.Answer = request => request.RequestUri!.Host == "upload.wikimedia.org" ? FakeNet.File(Jpeg, type) : Found(Page(8, "File:N3764D.jpg"));
        await Photo(app);
        Assert.NotEqual(HttpStatusCode.OK, (await app.Client().GetAsync("/api/v1/photos/8", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [InlineData("<a href='x'>Anna &amp; Ben</a>", "Anna & Ben")]
    [InlineData("<script>alert(1)</script>Anna", "Anna")]
    [InlineData("  <br>  ", null)]
    [InlineData(null, null)]
    public void Authors_are_plain_text(string? html, string? text) => Assert.Equal(text, Commons.Plain(html));
}

public sealed class LogoTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_logo_is_fetched_once()
    {
        using var app = new TestApp();
        app.Logos.Answer = _ => FakeNet.File(Png, "image/png");
        for (var i = 0; i < 3; i++)
        {
            var logo = await app.Client().GetAsync("/api/v1/airlines/DAL/logo", Cancel);
            Assert.Equal(Png, await logo.Content.ReadAsByteArrayAsync(Cancel));
        }
        Assert.Equal("https://images.kiwi.com/airlines/128/DL.png", Assert.Single(app.Logos.Urls));
    }

    [Theory]
    [InlineData("ZZZ")]
    [InlineData("dal")]
    [InlineData("DALX")]
    [InlineData("..%2F..%2Fx")]
    public async Task Only_airlines_that_exist_are_asked_about(string code)
    {
        using var app = new TestApp();
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync($"/api/v1/airlines/{code}/logo", Cancel)).StatusCode);
        Assert.Empty(app.Logos.Asked);
    }

    [Fact]
    public async Task Anything_but_a_png_means_there_is_no_logo_and_is_remembered()
    {
        using var app = new TestApp();
        app.Logos.Answer = _ => FakeNet.File("<html>"u8.ToArray(), "image/png");
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/v1/airlines/DAL/logo", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/v1/airlines/DAL/logo", Cancel)).StatusCode);
        Assert.Single(app.Logos.Asked);
    }

    [Fact]
    public async Task Logos_can_be_turned_off()
    {
        using var app = new TestApp(settings: new() { ["Logos:UrlTemplate"] = "" });
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/v1/airlines/DAL/logo", Cancel)).StatusCode);
        Assert.Contains("\"logos\":false", await app.Client().GetStringAsync("/api/v1/info", Cancel));
    }
}
