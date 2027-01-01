using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Planetime.Server.Tests;

public sealed class MapTests : IDisposable
{
    private readonly TestApp _app = new(settings: new() { ["Map:TilesUrl"] = "https://tiles.example.com/{z}/{x}/{y}.pbf", ["Map:MaxZoom"] = "13" });
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    public void Dispose() => _app.Dispose();

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task A_style_is_complete(string theme)
    {
        var text = await _app.Client().GetStringAsync($"/map/style/{theme}.json", Cancel);
        Assert.DoesNotContain("__", text);
        var style = JsonDocument.Parse(text).RootElement;
        Assert.StartsWith("https://planetime.example.com/map/glyphs/", style.GetProperty("glyphs").GetString());
        var tiles = style.GetProperty("sources").EnumerateObject().Select(source => source.Value).First(source => source.TryGetProperty("tiles", out _));
        Assert.Equal("https://tiles.example.com/{z}/{x}/{y}.pbf", tiles.GetProperty("tiles")[0].GetString());
        Assert.Equal(13, tiles.GetProperty("maxzoom").GetInt32());
    }

    [Fact]
    public async Task Every_font_a_style_names_has_glyphs()
    {
        HashSet<string> fonts = [];
        foreach (var theme in new[] { "dark", "light" })
        {
            var style = JsonDocument.Parse(await _app.Client().GetStringAsync($"/map/style/{theme}.json", Cancel)).RootElement;
            foreach (var layer in style.GetProperty("layers").EnumerateArray())
            {
                if (!layer.TryGetProperty("layout", out var layout) || !layout.TryGetProperty("text-font", out var stack)) continue;
                Assert.Equal(JsonValueKind.Array, stack.ValueKind);
                fonts.Add(string.Join(",", stack.EnumerateArray().Select(font => font.GetString())));
            }
        }
        Assert.NotEmpty(fonts);
        foreach (var font in fonts)
        {
            var glyphs = await _app.Client().GetAsync($"/map/glyphs/{Uri.EscapeDataString(font)}/0-255.pbf", Cancel);
            Assert.Equal(HttpStatusCode.OK, glyphs.StatusCode);
            Assert.Equal("application/x-protobuf", glyphs.Content.Headers.ContentType?.MediaType);
            Assert.True((await glyphs.Content.ReadAsByteArrayAsync(Cancel)).Length > 20_000, font);
        }
    }

    [Fact]
    public async Task A_range_nobody_drew_is_empty_and_not_missing()
    {
        var empty = await _app.Client().GetByteArrayAsync("/map/glyphs/Inter%20Medium/19968-20223.pbf", Cancel);
        Assert.Equal([0x0A, (byte)(empty.Length - 2), 0x0A, 12, .. "Inter Medium"u8, 0x12, 11, .. "19968-20223"u8], empty);
    }

    [Theory]
    [InlineData("/map/style/..%2Fstyle-dark.json")]
    [InlineData("/map/style/blue.json")]
    [InlineData("/map/glyphs/Comic%20Sans/0-255.pbf")]
    [InlineData("/map/glyphs/Inter%20Medium/0-254.pbf")]
    [InlineData("/map/glyphs/Inter%20Medium/1-256.pbf")]
    [InlineData("/map/glyphs/Inter%20Medium/..%2F..%2Fstyle-dark.pbf")]
    [InlineData("/map/glyphs/..%2F..%2F..%2F/0-255.pbf")]
    [InlineData("/map/glyphs/../0-255.pbf")]
    [InlineData("/map/glyphs/%2Fetc/0-255.pbf")]
    [InlineData("/map/sprites/..%2Fstyle-dark.json")]
    [InlineData("/map/sprites/..%5Cstyle-dark.json")]
    [InlineData("/map/sprites/%2E%2E%2F%2E%2E%2F%2E%2E%2Fappsettings.json")]
    [InlineData("/map/sprites/appsettings.json")]
    [InlineData("/map/sprites/planetime.exe")]
    public async Task Only_files_that_belong_to_the_map_are_served(string path) => Assert.Equal(HttpStatusCode.NotFound, (await _app.Client().GetAsync(path, Cancel)).StatusCode);

    [Theory]
    [InlineData("planetime.json", "application/json")]
    [InlineData("planetime.png", "image/png")]
    [InlineData("planetime@2x.png", "image/png")]
    public async Task Sprites_are_served(string file, string type) =>
        Assert.Equal(type, (await _app.Client().GetAsync($"/map/sprites/{file}", Cancel)).EnsureSuccessStatusCode().Content.Headers.ContentType?.MediaType);

    [Theory]
    [InlineData("airports", "Point")]
    [InlineData("runways", "LineString")]
    public async Task Airports_and_runways_are_compressed_and_not_sent_twice(string name, string geometry)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/map/{name}.geojson");
        request.Headers.AcceptEncoding.ParseAdd("gzip, br");
        var packed = (await _app.Client().SendAsync(request, Cancel)).EnsureSuccessStatusCode();
        Assert.Equal(["br"], packed.Content.Headers.ContentEncoding);
        Assert.Equal("Accept-Encoding", string.Join(",", packed.Headers.Vary));
        Assert.True(packed.Content.Headers.ContentLength < 400_000);
        using var unpacked = new BrotliStream(await packed.Content.ReadAsStreamAsync(Cancel), CompressionMode.Decompress);
        var features = (await JsonDocument.ParseAsync(unpacked, cancellationToken: Cancel)).RootElement.GetProperty("features");
        Assert.True(features.GetArrayLength() > 5000);
        Assert.Equal(geometry, features[0].GetProperty("geometry").GetProperty("type").GetString());

        request = new HttpRequestMessage(HttpMethod.Get, $"/map/{name}.geojson");
        request.Headers.AcceptEncoding.ParseAdd("br");
        request.Headers.IfNoneMatch.Add(packed.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await _app.Client().SendAsync(request, Cancel)).StatusCode);

        // And as it is for a client that takes no compression.
        Assert.StartsWith("{\"type\":\"FeatureCollection\"", await _app.Client().GetStringAsync($"/map/{name}.geojson", Cancel));
    }
}
