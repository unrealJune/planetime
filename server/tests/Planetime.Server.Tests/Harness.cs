using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Reference;

namespace Planetime.Server.Tests;

public sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 18, 40, 18, TimeSpan.Zero);
    public long Ms => Now.ToUnixTimeMilliseconds();
    public override DateTimeOffset GetUtcNow() => Now;
    public void Pass(TimeSpan time) => Now += time;
    public void Pass(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

/// <summary>The network, as one function. Remembers what was asked.</summary>
public sealed class FakeNet : HttpMessageHandler
{
    private readonly ConcurrentQueue<HttpRequestMessage> _asked = new();

    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
    /// <summary>When set, answers wait for it.</summary>
    public TaskCompletionSource? Hold { get; set; }
    public IReadOnlyList<HttpRequestMessage> Asked => [.. _asked];
    public IReadOnlyList<string> Urls => [.. _asked.Select(request => request.RequestUri!.AbsoluteUri)];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        _asked.Enqueue(request);
        if (Hold is { } hold) await hold.Task.WaitAsync(cancel);
        return Answer(request);
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Csv(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    public static HttpResponseMessage File(byte[] body, string type)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        response.Content.Headers.ContentType = new(type);
        return response;
    }
}

public sealed class FakeClients(FakeNet net) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(net, disposeHandler: false);
}

/// <summary>Writes the JSON a readsb server would.</summary>
public static class Sky
{
    public const string Delta2824 = """{"hex":"a44cfd","flight":"DAL2824 ","r":"N3764D","t":"B738","alt_baro":2725,"gs":169.2,"track":231.04,"baro_rate":-704,"category":"A3","lat":39.223400,"lon":-84.601200,"seen_pos":0.247}""";

    public static string Plane(string hex, double lat, double lon, string callsign = "", object? altitude = null, double speed = 400, double track = 90) => JsonSerializer.Serialize(new
    {
        hex,
        flight = callsign.PadRight(8),
        t = "B738",
        alt_baro = altitude ?? 35000,
        gs = speed,
        track,
        lat,
        lon,
        seen_pos = 0,
    });

    public static HttpResponseMessage Answer(long now, int? remaining = null, int limit = 500, params string[] aircraft)
    {
        var response = FakeNet.Json($$"""{"ac":[{{string.Join(",", aircraft)}}],"now":{{now}},"total":{{aircraft.Length}}}""");
        if (remaining is null) return response;
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit", $"{limit}, {limit};w=86400");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", $"{remaining}");
        response.Headers.TryAddWithoutValidation("x-ratelimit-reset", "18419");
        return response;
    }
}

/// <summary>A live feed on a fake network, without a web server round it.</summary>
public sealed class FeedRig
{
    public FakeClock Clock { get; } = new();
    public FakeNet Net { get; } = new();
    /// <summary>Where files of routes come from. There are none unless a test has some.</summary>
    public FakeNet RouteFiles { get; } = new();
    public Itineraries Itineraries { get; }
    public IReadOnlyList<Feed> Sources { get; }
    public Borders Borders { get; }
    public AircraftStore Store { get; }
    public LiveFeed Feed { get; }

    public FeedRig(params FeedOptions[] sources)
    {
        if (sources.Length == 0) sources = [Source("adsb.fi")];
        var types = new AircraftTypes();
        Sources = [.. sources.Select(source => new Feed(source, new FakeClients(Net), types, Clock, NullLogger.Instance))];
        Itineraries = new Itineraries(
            new Routes(new RoutesOptions(), new FakeClients(RouteFiles), Airports, Clock, NullLogger<Routes>.Instance), new Airlines(), Clock, NullLogger<Itineraries>.Instance);
        Borders = new Borders(Sources);
        Store = new AircraftStore(Clock, new Estimates(Borders, Itineraries));
        Feed = new LiveFeed(Sources, Store, Borders, Itineraries, new FeedsOptions(), Clock, NullLogger<LiveFeed>.Instance);
    }

    public static Airports Airports { get; } = new();

    /// <summary>Waits, in real time, for something that happens behind everybody's back.</summary>
    public static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(done());
    }

    public static FeedOptions Source(string name, int requestsPerDay = 500) => new()
    {
        Name = name,
        BaseUrl = $"https://{name}.example.com/v2",
        PointPath = "point/{lat}/{lon}/{radius}",
        CallsignPath = "callsign/{callsign}",
        RegistrationPath = "registration/{registration}",
        HexPath = "hex/{hex}",
        RequestsPerDay = requestsPerDay,
        MinIntervalMs = 0,
    };
}

public sealed class LogLines : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> _lines = new();
    public string Text => string.Join('\n', _lines);
    public ILogger CreateLogger(string category) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => _lines.Enqueue($"{format(state, error)} {error}");
    public void Dispose() { }
}

/// <summary>An identity provider that signs with a key made for this test run.</summary>
public sealed class FakeIdentityProvider
{
    public const string Issuer = "https://auth.example.com/application/o/planetime/";
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test-key" };

    public FakeNet Net { get; }

    public FakeIdentityProvider()
    {
        var keys = new JsonWebKeySet();
        var key = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });
        Net = new FakeNet
        {
            Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/jwks", StringComparison.Ordinal)
                ? FakeNet.Json(JsonSerializer.Serialize(new { keys = new[] { new { kty = key.Kty, use = "sig", kid = key.KeyId, n = key.N, e = key.E, alg = "RS256" } } }))
                : FakeNet.Json(JsonSerializer.Serialize(new { issuer = Issuer, jwks_uri = Issuer + "jwks", authorization_endpoint = Issuer + "authorize", token_endpoint = Issuer + "token" })),
        };
    }

    public string Token(string audience = "planetime-client", string issuer = Issuer, string[]? groups = null, TimeSpan? validFor = null, SecurityKey? key = null)
    {
        var expires = DateTime.UtcNow + (validFor ?? TimeSpan.FromMinutes(5));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = expires.AddHours(-1),
            IssuedAt = expires.AddHours(-1),
            Expires = expires,
            Claims = new Dictionary<string, object> { ["sub"] = "someone", ["groups"] = groups ?? [] },
            SigningCredentials = new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256),
        });
    }
}

/// <summary>A real HTTP server on this machine that answers as told and remembers what it was sent.</summary>
public sealed class LocalServer : IAsyncDisposable
{
    public sealed record Request(string Method, string Path, IHeaderDictionary Headers, byte[] Body)
    {
        public string Text => Encoding.UTF8.GetString(Body);
    }

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<Request> _received = new();

    public Func<HttpRequest, IResult> Answer { get; set; } = _ => Results.Ok();
    public IReadOnlyList<Request> Received => [.. _received];
    public string Url => _app.Urls.First();

    private LocalServer(WebApplication app) => _app = app;

    public static async Task<LocalServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var server = new LocalServer(builder.Build());
        server._app.Map("/{**path}", async (HttpRequest request) =>
        {
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body);
            server._received.Enqueue(new Request(request.Method, request.Path, new HeaderDictionary(request.Headers.ToDictionary()), body.ToArray()));
            return server.Answer(request);
        });
        await server._app.StartAsync();
        return server;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

/// <summary>The real server on an in-memory transport, with its own empty data directory and no network.</summary>
public sealed class TestApp : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("planetime-test-").FullName;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly bool _kestrel;

    public FakeClock Clock { get; } = new();
    public FakeNet Feed { get; } = new();
    public FakeNet Routes { get; } = new();
    public FakeNet Commons { get; } = new();
    public FakeNet Logos { get; } = new();
    public FakeNet Swim { get; } = new();
    public FakeNet Liveries { get; } = new();
    public FakeNet OpenSky { get; } = new();
    public FakeIdentityProvider IdentityProvider { get; } = new();
    public LogLines Logs { get; } = new();
    public string DataDir { get; }
    public IServiceProvider Services => _factory.Services;

    /// <param name="oidc">Whether people have to sign in.</param>
    /// <param name="web">Files of the web app, by path. None means there is no web app.</param>
    /// <param name="dataDir">A directory to share between two servers, to test a restart.</param>
    /// <param name="environment">Production unless the test is about development.</param>
    /// <param name="settings">Further configuration.</param>
    /// <param name="fakeNet">False leaves the real HTTP clients in place, for a test that has servers of its own to point them at.</param>
    /// <param name="kestrel">Listens on a real socket, for what the in-memory transport does not do.</param>
    /// <param name="services">Further services.</param>
    public TestApp(
        bool oidc = false, Dictionary<string, string>? web = null, string? dataDir = null, string environment = "Production", Dictionary<string, string>? settings = null,
        bool fakeNet = true, bool kestrel = false, Action<IServiceCollection>? services = null)
    {
        _kestrel = kestrel;
        DataDir = dataDir ?? Path.Combine(_dir, "data");
        var webRoot = Path.Combine(_dir, "wwwroot");
        Directory.CreateDirectory(webRoot);
        foreach (var (name, content) in web ?? [])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(webRoot, name))!);
            File.WriteAllText(Path.Combine(webRoot, name), content);
        }

        var values = new Dictionary<string, string>
        {
            [WebHostDefaults.WebRootKey] = webRoot,
            ["DATA_DIR"] = DataDir,
            ["Auth:Mode"] = oidc ? "Oidc" : "None",
            ["Feeds:Sources:0:MinIntervalMs"] = "0",
            // Tests count requests, and this makes some of its own.
            ["Feeds:World:Enabled"] = "false",
            ["Routes:Learn"] = "false",
        };
        if (oidc)
        {
            values["Auth:Authority"] = FakeIdentityProvider.Issuer;
            values["Auth:ClientId"] = "planetime-client";
        }
        foreach (var (key, value) in settings ?? []) values[key] = value;

        Feed.Answer = _ => Sky.Answer(Clock.Ms, 400, 500, Sky.Delta2824);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment(environment);
            foreach (var (key, value) in values) host.UseSetting(key, value);
            host.ConfigureTestServices(all =>
            {
                all.RemoveAll<TimeProvider>();
                all.AddSingleton<TimeProvider>(Clock);
                // Only the console: telemetry has a provider of its own here.
                foreach (var console in all.Where(service => service.ImplementationType == typeof(ConsoleLoggerProvider)).ToList()) all.Remove(console);
                all.AddSingleton<ILoggerProvider>(Logs);
                foreach (var (name, net) in new[] { ("feed", Feed), ("routes", Routes), ("commons", Commons), ("logos", Logos), ("swim", Swim), ("liveries", Liveries), ("opensky", OpenSky) })
                {
                    if (!fakeNet || (name == "feed" && values.ContainsKey("PLANETIME_REPLAY"))) continue;
                    all.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => net);
                }
                all.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt => jwt.BackchannelHttpHandler = IdentityProvider.Net);
                services?.Invoke(all);
            });
        });
        if (kestrel) _factory.UseKestrel(0);
    }

    public HttpClient Client(string? token = null)
    {
        var client = _kestrel ? _factory.CreateClient() : _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://planetime.example.com") });
        if (token is not null) client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    public void Dispose()
    {
        _factory.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
