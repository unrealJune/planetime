using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Planetime.Server;
using Planetime.Server.Auth;
using Planetime.Server.Endpoints;
using Planetime.Server.Feeds;
using Planetime.Server.Feeds.Replay;
using Planetime.Server.Swim;
using Planetime.Server.Flights;
using Planetime.Server.Liveries;
using Planetime.Server.Logos;
using Planetime.Server.Map;
using Planetime.Server.Photos;
using Planetime.Server.Reference;
using Planetime.Server.Telemetry;
using Planetime.Server.Ways;
using Planetime.Server.Web;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var server = ServerOptions.Load(config);
var auth = AuthOptions.Load(config);
var swim = config.GetSection("Swim").Get<SwimOptions>() ?? new SwimOptions();
var feeds = swim.Lead(config.GetSection("Feeds").Get<FeedsOptions>() ?? new FeedsOptions());
var telemetry = TelemetryOptions.Load(config);
var replay = ReplayModes.Parse(config["PLANETIME_REPLAY"] is { Length: > 0 } wanted ? wanted : feeds.Replay);
if (replay != ReplayMode.Off && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("The simulated sky (Feeds:Replay, PLANETIME_REPLAY) is for development only.");
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(server);
builder.Services.AddSingleton(feeds);
builder.Services.AddSingleton(swim);
var routes = swim.Lead(config.GetSection("Routes").Get<RoutesOptions>() ?? new RoutesOptions());
builder.Services.AddSingleton(routes);
builder.Services.AddSingleton(config.GetSection("Photos").Get<PhotosOptions>() ?? new PhotosOptions());
builder.Services.AddSingleton(config.GetSection("Liveries").Get<LiveriesOptions>() ?? new LiveriesOptions());
builder.Services.AddSingleton(config.GetSection("OpenSky").Get<OpenSkyOptions>() ?? new OpenSkyOptions());
builder.Services.AddSingleton(config.GetSection("Logos").Get<LogosOptions>() ?? new LogosOptions());
builder.Services.AddSingleton(config.GetSection("Map").Get<MapOptions>() ?? new MapOptions());
builder.Services.AddSingleton(config.GetSection("Web").Get<WebOptions>() ?? new WebOptions());

// ---------------------------------------------------------------- what the server asks of others

// Every client: our name, a timeout, a size limit, and no request logging, because addresses hold positions and headers hold keys.
IHttpClientBuilder AddSource(string name, TimeSpan timeout, int maxMegabytes, bool redirects = false) => builder.Services
    .AddHttpClient(name, http =>
    {
        http.Timeout = timeout;
        http.MaxResponseContentBufferSize = maxMegabytes * 1024 * 1024;
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", server.UserAgent);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = redirects,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        // Our trace is no business of theirs.
        ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator(),
    })
    .AddHttpMessageHandler(() => new SourceHandler(name))
    .RemoveAllLoggers();

var feedClient = AddSource(Feed.ClientName, TimeSpan.FromSeconds(15), 20);
AddSource(SwimClient.ClientName, TimeSpan.FromSeconds(3), 5);
AddSource(Routes.ClientName, TimeSpan.FromSeconds(8), 1);
AddSource(Commons.ClientName, TimeSpan.FromSeconds(20), 10, redirects: true);
AddSource(AircraftLiveries.ClientName, TimeSpan.FromSeconds(10), 3);
AddSource(OpenSky.ClientName, TimeSpan.FromSeconds(20), 2);
AddSource(AirlineLogos.ClientName, TimeSpan.FromSeconds(10), 1);
AddSource(TelemetryRelay.ClientName, TimeSpan.FromSeconds(5), 1);

// ---------------------------------------------------------------- the sky, and what is known about it

builder.Services.AddSingleton<Airports>();
builder.Services.AddSingleton<Airlines>();
builder.Services.AddSingleton<AircraftTypes>();
builder.Services.AddSingleton<Countries>();

foreach (var source in feeds.Sources.Where(source => source.Enabled))
{
    builder.Services.AddSingleton(services => new Feed(
        source, services.GetRequiredService<IHttpClientFactory>(), services.GetRequiredService<AircraftTypes>(),
        services.GetRequiredService<TimeProvider>(), services.GetRequiredService<ILogger<Feed>>()));
}
builder.Services.AddSingleton<Borders>();
builder.Services.AddSingleton<Itineraries>();
builder.Services.AddSingleton<KnownWays>();
builder.Services.AddSingleton<Corridors>();
builder.Services.AddSingleton<CorridorMap>();
builder.Services.AddSingleton<Estimates>();
builder.Services.AddSingleton<AircraftStore>();
builder.Services.AddSingleton<LiveFeed>();
if (replay != ReplayMode.Off)
{
    builder.Services.AddSingleton<ReplaySky>();
    builder.Services.AddHostedService(services => ActivatorUtilities.CreateInstance<ReplayHistory>(services, replay));
    feedClient.ConfigurePrimaryHttpMessageHandler(services => ActivatorUtilities.CreateInstance<ReplayHandler>(services, replay));
}
else if (feeds.World.Enabled)
{
    builder.Services.AddSingleton<WorldMemory>();
    builder.Services.AddHostedService<World>();
}

builder.Services.AddSingleton<Routes>();
builder.Services.AddSingleton<SwimClient>();
builder.Services.AddSingleton<OpenSky>();
builder.Services.AddSingleton<FlightDetails>();
if (routes.Learn && replay == ReplayMode.Off)
{
    builder.Services.AddSingleton<WaysFile>();
    builder.Services.AddSingleton<CorridorsFile>();
    builder.Services.AddHostedService<Learner>();
}
builder.Services.AddSingleton<Search>();
builder.Services.AddSingleton<Commons>();
builder.Services.AddSingleton<AircraftPhotos>();
builder.Services.AddSingleton<AircraftLiveries>();
builder.Services.AddSingleton<AirlineLogos>();
builder.Services.AddSingleton<MapAssets>();
builder.Services.AddSingleton<MapData>();
builder.Services.AddSingleton<ServerInfo>();
builder.Services.AddSingleton<Readiness>();
builder.AddPlanetimeTelemetry(telemetry);

// ---------------------------------------------------------------- web

builder.Services.AddPlanetimeAuth(auth, builder.Environment);
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
// Nothing here mixes a secret with text an attacker chooses, which is what makes compressing over HTTPS unsafe elsewhere.
builder.Services.AddResponseCompression(compression =>
{
    compression.EnableForHttps = true;
    compression.MimeTypes =
    [
        "application/json", "application/problem+json", "application/x-protobuf",
        "text/html", "text/css", "text/javascript", "application/javascript", "application/wasm", "image/svg+xml", "font/ttf", "application/x-font-ttf",
    ];
});
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // The pod is only reachable through the ingress, which sets these.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Far above what the app does, even while a map loads its glyphs; it only stops something that has run wild.
    limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => RateLimitPartition.GetTokenBucketLimiter(
        http.User.FindFirstValue("sub") ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new TokenBucketRateLimiterOptions { TokenLimit = 600, TokensPerPeriod = 20, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0 }));
});
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 0;
});
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(10));

var app = builder.Build();

app.UseForwardedHeaders();
app.Use(async (http, next) =>
{
    var started = Stopwatch.GetTimestamp();
    http.Response.OnStarting(() =>
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        // Answers say where somebody is looking, so nothing may keep them unless the route says it can.
        if (http.Request.Path.StartsWithSegments("/api") && http.Response.Headers.CacheControl.Count == 0) http.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    });
    await next(http);
    // The route's pattern, never the address asked for: a query string holds a position, or a sign-in code.
    if (http.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } route } && route is not ("/healthz" or "/readyz" or "/api/v1/telemetry/traces" or "/api/v1/telemetry/logs"))
    {
        app.Logger.LogInformation("{Method} {Route} {Status} in {Milliseconds} ms", http.Request.Method, route, http.Response.StatusCode, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseResponseCompression();
app.UseWebFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapInfo();
app.MapMapFiles();
app.MapAircraft();
app.MapTelemetry();
app.MapWebApp();

if (auth.Mode == AuthMode.None)
{
    app.Logger.LogWarning("Auth:Mode is None: everyone who can reach this server can use it, and what its sources allow.");
}
if (replay != ReplayMode.Off) app.Logger.LogWarning("Serving a simulated sky over Cincinnati ({Mode}). No position source is asked.", replay);
app.Logger.LogInformation(
    "Planetime {Version}: positions from {Sources}, flight plans {Plans}",
    ServerOptions.Version, string.Join(", ", feeds.Sources.Where(source => source.Enabled).Select(source => source.Name)), swim.Enabled ? "on" : "off");
app.Logger.LogInformation("Data is in {DataDir}", server.DataDir);

app.Run();

/// <summary>Lets the tests build a host from this exact pipeline.</summary>
public partial class Program;
