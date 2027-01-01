using Microsoft.Net.Http.Headers;
using Planetime.Server.Map;

namespace Planetime.Server.Endpoints;

/// <summary>Public map files. MapLibre fetches these itself, without the app's access token, and they say nothing about anyone.</summary>
public static class MapEndpoints
{
    private const string OneDay = "public, max-age=86400";
    private const string OneMonth = "public, max-age=2592000";

    public static void MapMapFiles(this IEndpointRouteBuilder app)
    {
        app.MapGet("/map/style/{theme}.json", StyleAsync).AllowAnonymous();
        app.MapGet("/map/glyphs/{fontstack}/{range}.pbf", GlyphsAsync).AllowAnonymous().DisableHttpMetrics();
        app.MapGet("/map/sprites/{file}", Sprite).AllowAnonymous().DisableHttpMetrics();
        app.MapGet("/map/airports.geojson", (HttpContext http, MapData data) => Packed(http, data.Airports)).AllowAnonymous();
        app.MapGet("/map/runways.geojson", (HttpContext http, MapData data) => Packed(http, data.Runways)).AllowAnonymous();
    }

    private static async Task<IResult> StyleAsync(string theme, HttpContext http, MapAssets assets, ServerOptions server, CancellationToken cancel)
    {
        if (await assets.StyleAsync(theme, server.BaseUrl(http.Request), cancel) is not { } style) return Results.NotFound();
        // The addresses in it depend on the host that was asked, so a shared cache must not hand it on.
        http.Response.Headers.CacheControl = "private, max-age=300";
        return Results.Text(style, "application/json");
    }

    private static async Task<IResult> GlyphsAsync(string fontstack, string range, HttpResponse response, MapAssets assets, CancellationToken cancel)
    {
        if (await assets.GlyphsAsync(fontstack, range, cancel) is not { } glyphs) return Results.NotFound();
        response.Headers.CacheControl = OneMonth;
        return Results.Bytes(glyphs, "application/x-protobuf");
    }

    private static IResult Sprite(string file, HttpResponse response, MapAssets assets)
    {
        if (assets.Sprite(file) is not var (path, type)) return Results.NotFound();
        response.Headers.CacheControl = OneDay;
        return Results.File(path, type, lastModified: File.GetLastWriteTimeUtc(path));
    }

    private static IResult Packed(HttpContext http, PackedDocument document)
    {
        var accepted = http.Request.GetTypedHeaders().AcceptEncoding.Where(encoding => encoding.Quality is not 0).Select(encoding => encoding.Value.Value).ToHashSet();
        var (body, encoding) = accepted.Contains("br") ? (document.Brotli, "br") : accepted.Contains("gzip") ? (document.Gzip, "gzip") : (document.Plain, null);
        http.Response.Headers.Vary = HeaderNames.AcceptEncoding;
        http.Response.Headers.CacheControl = OneDay;
        if (encoding is not null) http.Response.Headers.ContentEncoding = encoding;
        return Results.Bytes(body, "application/geo+json", entityTag: new EntityTagHeaderValue($"\"{document.Tag}-{encoding ?? "plain"}\""));
    }
}
