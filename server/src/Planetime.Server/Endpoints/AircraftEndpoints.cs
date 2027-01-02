using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Liveries;
using Planetime.Server.Logos;
using Planetime.Server.Photos;
using Planetime.Server.Ways;

namespace Planetime.Server.Endpoints;

/// <summary>The signed-in API. None of these opts out of the fallback policy.</summary>
public static class AircraftEndpoints
{
    private const int MaxAircraft = 1500;

    public static void MapAircraft(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        api.MapGet("/aircraft", LookAsync);
        api.MapGet("/aircraft/{hex}", OpenAsync);
        api.MapGet("/corridors", Corridors);
        api.MapGet("/aircraft/{hex}/photo", PhotoAsync);
        api.MapGet("/photos/{id:long}", ImageAsync);
        api.MapGet("/aircraft/{hex}/livery", LiveryAsync);
        api.MapGet("/liveries/{id}", DrawingAsync);
        api.MapGet("/airlines/{icao}/logo", LogoAsync);
        api.MapGet("/search", SearchAsync);
    }

    private static async Task<IResult> LookAsync(string? bbox, bool? known, LiveFeed feed, Itineraries itineraries, TimeProvider clock, CancellationToken cancel)
    {
        if (!Bbox.TryParse(bbox, out var view)) return Problem(400, "bbox must be west,south,east,north in degrees.");
        var seen = known == true ? feed.Recall(view) : await feed.LookAsync(view, cancel);
        List<Aircraft> shown = [.. Thinning.Thin(seen.Aircraft, view, MaxAircraft)];
        // For the next estimate. Nobody waits for it.
        if (known != true) itineraries.Want(shown, lookedAt: true);
        return Results.Json(new
        {
            now = clock.GetUtcNow().ToUnixTimeMilliseconds(),
            refreshAfterMs = seen.RefreshAfterMs,
            feed = seen.Feed,
            truncated = seen.Aircraft.Count > shown.Count,
            aircraft = shown,
        });
    }

    /// <summary>As GeoJSON, which a map takes as it is. What is equally busy goes in one piece, and the busiest is drawn last, over the others.</summary>
    private static IResult Corridors(string? bbox, CorridorMap map, HttpResponse response)
    {
        if (!Bbox.TryParse(bbox, out var view)) return Problem(400, "bbox must be west,south,east,north in degrees.");
        var (lanes, truncated) = map.In(view);
        response.Headers.CacheControl = "private, max-age=300";
        return Results.Json(new
        {
            type = "FeatureCollection",
            truncated,
            features = lanes.GroupBy(lane => lane.Strength).OrderBy(equal => equal.Key).Select(equal => new
            {
                type = "Feature",
                properties = new { strength = Math.Round(equal.Key, 2) },
                geometry = new { type = "MultiLineString", coordinates = equal.Select(lane => lane.Line.Select(spot => new[] { Math.Round(spot.Lon, 3), Math.Round(spot.Lat, 3) })) },
            }),
        });
    }

    private static async Task<IResult> OpenAsync(string hex, FlightDetails flights, CancellationToken cancel) =>
        await flights.DescribeAsync(hex, cancel) is { } detail ? Results.Json(detail) : Problem(404, "This aircraft has not been seen in the last 10 minutes.");

    private static async Task<IResult> PhotoAsync(string hex, FlightDetails flights, AircraftPhotos photos, CancellationToken cancel)
    {
        if (flights.Find(hex)?.Aircraft.Registration is not { } registration) return Problem(404, "This aircraft is not in sight, or its registration is not known.");
        try
        {
            return await photos.FindAsync(registration, cancel) is { } photo
                ? Results.Json(new
                {
                    imageUrl = $"/api/v1/photos/{photo.Id}",
                    width = photo.Width,
                    height = photo.Height,
                    author = photo.Author,
                    license = photo.License,
                    licenseUrl = photo.LicenseUrl,
                    sourceUrl = photo.SourceUrl,
                })
                : Problem(404, "There is no freely licensed photo of this aircraft.");
        }
        catch (CommonsUnavailableException)
        {
            return Problem(503, "Wikimedia Commons cannot be searched right now.");
        }
    }

    private static async Task<IResult> ImageAsync(long id, AircraftPhotos photos, HttpResponse response, CancellationToken cancel)
    {
        try
        {
            return await photos.OpenAsync(id, cancel) is { } path ? Cached(response, TimeSpan.FromDays(30), path, "image/jpeg") : Problem(404, "There is no such photo.");
        }
        catch (CommonsUnavailableException)
        {
            return Problem(503, "The photo cannot be fetched right now.");
        }
    }

    private static async Task<IResult> LiveryAsync(string hex, FlightDetails flights, AircraftLiveries liveries, CancellationToken cancel)
    {
        if (flights.Find(hex)?.Aircraft.Registration is not { } registration) return Problem(404, "This aircraft is not in sight, or its registration is not known.");
        return await liveries.FindAsync(registration, cancel) is { } livery
            ? Results.Json(new
            {
                name = livery.Name,
                special = livery.Special,
                imageUrl = $"/api/v1/liveries/{livery.Id}",
                width = livery.Width,
                height = livery.Height,
                credit = EveryLivery.Credit,
                sourceUrl = livery.SourceUrl,
            })
            : Problem(404, "There is no drawing of this aircraft.");
    }

    private static async Task<IResult> DrawingAsync(string id, AircraftLiveries liveries, HttpResponse response, CancellationToken cancel) =>
        // Aircraft are painted over now and then, and this address stays the same.
        await liveries.OpenAsync(id, cancel) is { } path ? Cached(response, TimeSpan.FromDays(7), path, "image/webp") : Problem(404, "There is no such drawing.");

    private static async Task<IResult> LogoAsync(string icao, AirlineLogos logos, HttpResponse response, CancellationToken cancel) =>
        await logos.FindAsync(icao, cancel) is { } path ? Cached(response, TimeSpan.FromDays(7), path, "image/png") : Problem(404, "There is no logo for this airline.");

    private static async Task<IResult> SearchAsync(string? q, Search search, CancellationToken cancel) =>
        q?.Trim().Length is >= 2 and <= 40 ? Results.Json(await search.FindAsync(q, cancel)) : Problem(400, "q must be 2 to 40 characters.");

    private static IResult Cached(HttpResponse response, TimeSpan age, string path, string type)
    {
        response.Headers.CacheControl = $"private, max-age={(int)age.TotalSeconds}";
        return Results.File(path, type, lastModified: File.GetLastWriteTimeUtc(path));
    }

    private static IResult Problem(int status, string title) => Results.Problem(statusCode: status, title: title);
}
