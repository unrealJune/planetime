using Planetime.Server.Auth;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Liveries;
using Planetime.Server.Logos;
using Planetime.Server.Photos;
using Planetime.Server.Swim;
using Planetime.Server.Telemetry;
using Planetime.Server.Ways;

namespace Planetime.Server.Endpoints;

/// <summary>What anyone may ask before signing in.</summary>
public static class InfoEndpoints
{
    public static void MapInfo(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", () => Results.Json(new { status = "ok", version = ServerOptions.Version })).AllowAnonymous().DisableRateLimiting().DisableHttpMetrics();
        app.MapGet("/readyz", (Readiness readiness) => readiness.Check() is { } problem ? Results.Problem(problem, statusCode: 503) : Results.Json(new { status = "ready" }))
            .AllowAnonymous().DisableRateLimiting().DisableHttpMetrics();
        app.MapGet("/api/v1/info", (HttpRequest request, ServerInfo info) => Results.Json(info.Describe(request))).AllowAnonymous();
        app.MapGet("/.well-known/oauth-protected-resource", (HttpRequest request, ServerInfo info) => Results.Json(info.ProtectedResource(request))).AllowAnonymous();
    }
}

/// <summary>Whether this server can do its work: it needs its data directory. Being unable to reach a source is not a reason to restart it.</summary>
public sealed class Readiness(ServerOptions server)
{
    public string? Check()
    {
        try
        {
            Directory.CreateDirectory(server.DataDir);
            var probe = Path.Combine(server.DataDir, ".ready");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "The data directory cannot be written to.";
        }
    }
}

public sealed class ServerInfo(ServerOptions server, AuthOptions auth, FeedsOptions feeds, AirlineLogos logos, AircraftPhotos photos, AircraftLiveries liveries, OpenSkyOptions openSky, SwimOptions swim, TelemetryOptions telemetry, CorridorsFile? corridors = null)
{
    public object Describe(HttpRequest request)
    {
        var url = server.BaseUrl(request);
        var signsIn = auth.Mode == AuthMode.Oidc;
        return new
        {
            name = "Planetime",
            version = ServerOptions.Version,
            auth = new
            {
                mode = signsIn ? "oidc" : "none",
                issuer = signsIn ? auth.Authority : null,
                clientId = signsIn ? auth.ClientId : null,
                scopes = signsIn ? auth.Scopes : [],
            },
            map = new { darkStyleUrl = $"{url}/map/style/dark.json", lightStyleUrl = $"{url}/map/style/light.json" },
            features = new { photos = photos.Enabled, logos = logos.Enabled, flightPlans = swim.Enabled, liveries = liveries.Enabled, corridors = corridors is not null, telemetry = telemetry.Enabled },
            attribution = Attribution(),
        };
    }

    public object ProtectedResource(HttpRequest request)
    {
        var document = new Dictionary<string, object> { ["resource"] = server.BaseUrl(request), ["resource_name"] = "Planetime" };
        // RFC 9728 wants empty lists left out.
        if (auth.Mode == AuthMode.Oidc)
        {
            document["authorization_servers"] = new[] { auth.Authority };
            document["scopes_supported"] = auth.Scopes;
            document["bearer_methods_supported"] = new[] { "header" };
        }
        return document;
    }

    private IEnumerable<object> Attribution()
    {
        foreach (var source in feeds.Sources.Where(source => source.Enabled && source.Attribution.Text != "")) yield return Entry(source.Attribution.Text, source.Attribution.Detail, source.Attribution.Url);
        if (openSky.Enabled) yield return Entry("The OpenSky Network", "Where a flight has been since takeoff", "https://opensky-network.org/");
        yield return Entry("Virtual Radar Server", "Routes and airlines, CC0", "https://github.com/vradarserver/standing-data");
        yield return Entry("OurAirports", "Airports and runways, public domain", "https://ourairports.com/data/");
        yield return Entry("OpenStreetMap", "Map data, ODbL 1.0", "https://www.openstreetmap.org/copyright");
        yield return Entry("OpenMapTiles", "Map schema, CC BY 4.0", "https://openmaptiles.org/");
        if (photos.Enabled) yield return Entry("Wikimedia Commons", "Aircraft photos, each under its own license", "https://commons.wikimedia.org/");
        if (liveries.Enabled) yield return Entry("Every livery", "Aircraft images: everylivery.com", "https://everylivery.com/");
    }

    private static object Entry(string text, string detail, string url) => new { text, detail, url };
}
