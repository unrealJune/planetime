using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Tests;

/// <summary>Spans and metrics are heard by everyone in the process, so these tests have it to themselves.</summary>
[CollectionDefinition(nameof(TelemetryTests), DisableParallelization = true)]
public sealed class TelemetryCollection;

/// <summary>Against a collector on this machine. Nothing here knows a real one.</summary>
[Collection(nameof(TelemetryTests))]
public sealed class TelemetryTests : IAsyncLifetime
{
    private const string Spans = """{"resourceSpans":[{"scopeSpans":[]}]}""";
    private const string LogLines = """{"resourceLogs":[]}""";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private LocalServer _collector = null!;

    public async ValueTask InitializeAsync() => _collector = await LocalServer.StartAsync();
    public ValueTask DisposeAsync() => _collector.DisposeAsync();

    private Dictionary<string, string> On(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string> { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = _collector.Url };
        foreach (var (key, value) in more) settings[key] = value;
        return settings;
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    // ------------------------------------------------------------ off

    [Fact]
    public async Task Without_a_collector_nothing_is_set_up()
    {
        using var app = new TestApp();
        Assert.Contains("\"telemetry\":false", await app.Client().GetStringAsync("/api/v1/info", Cancel));
        Assert.Null(app.Services.GetService<TracerProvider>());
        Assert.Null(app.Services.GetService<MeterProvider>());
        Assert.Null(app.Services.GetService<LoggerProvider>());
        foreach (var signal in new[] { "traces", "logs" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await app.Client().PostAsync($"/api/v1/telemetry/{signal}", Json(Spans), Cancel)).StatusCode);
        }
    }

    [Fact]
    public async Task The_standard_switch_turns_all_of_it_off()
    {
        using var app = new TestApp(settings: On(("OTEL_SDK_DISABLED", "true")));
        Assert.Contains("\"telemetry\":false", await app.Client().GetStringAsync("/api/v1/info", Cancel));
        Assert.Null(app.Services.GetService<TracerProvider>());
    }

    [Fact]
    public void A_wrong_address_is_refused_without_being_repeated()
    {
        using var app = new TestApp(settings: new() { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "otlp.example.com:4318" });
        var error = Assert.ThrowsAny<InvalidOperationException>(() => app.Client());
        Assert.DoesNotContain("otlp.example.com", error.ToString());
    }

    // ------------------------------------------------------------ the relay

    [Theory]
    [InlineData("traces", Spans)]
    [InlineData("logs", LogLines)]
    public async Task What_an_app_sends_reaches_the_collector_as_it_is(string signal, string body)
    {
        using var app = new TestApp(oidc: true, settings: On(("OTEL_EXPORTER_OTLP_HEADERS", "authorization=Bearer%20collector-key,x-team=sky")));
        Assert.Contains("\"telemetry\":true", await app.Client().GetStringAsync("/api/v1/info", Cancel));

        var response = await app.Client(app.IdentityProvider.Token()).PostAsync($"/api/v1/telemetry/{signal}", Json(body), Cancel);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var passedOn = Assert.Single(_collector.Received, request => request.Path == $"/v1/{signal}" && request.Headers.ContentType == "application/json");
        Assert.Equal(("POST", body), (passedOn.Method, passedOn.Text));
        // The collector's key, and not the token of whoever sent this.
        Assert.Equal("Bearer collector-key", passedOn.Headers.Authorization);
        Assert.Equal("sky", passedOn.Headers["x-team"]);
        Assert.False(passedOn.Headers.ContainsKey("traceparent"));
    }

    [Theory]
    [InlineData("traces")]
    [InlineData("logs")]
    public async Task Only_people_who_are_signed_in_may_send(string signal)
    {
        using var app = new TestApp(oidc: true, settings: On());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().PostAsync($"/api/v1/telemetry/{signal}", Json(Spans), Cancel)).StatusCode);
        Assert.DoesNotContain(_collector.Received, request => request.Headers.ContentType == "application/json");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"resourceSpans":{}}""")]
    [InlineData(LogLines)]
    public async Task Anything_that_is_not_a_list_of_spans_is_a_400(string body)
    {
        using var app = new TestApp(settings: On());
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client().PostAsync("/api/v1/telemetry/traces", Json(body), Cancel)).StatusCode);
        Assert.DoesNotContain(_collector.Received, request => request.Headers.ContentType == "application/json");
    }

    [Theory]
    [InlineData("application/x-protobuf", null)]
    [InlineData("text/plain", null)]
    [InlineData(null, null)]
    [InlineData("application/json", "gzip")]
    public async Task Only_plain_json_is_taken(string? type, string? encoding)
    {
        using var app = new TestApp(settings: On());
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(Spans));
        if (type is not null) content.Headers.ContentType = new MediaTypeHeaderValue(type);
        if (encoding is not null) content.Headers.ContentEncoding.Add(encoding);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await app.Client().PostAsync("/api/v1/telemetry/traces", content, Cancel)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_megabyte_is_the_most_it_takes(bool announced)
    {
        // On a real socket: the server's own limit is zero, and only there does it count.
        using var app = new TestApp(settings: On(), kestrel: true);
        HttpContent Body(int bytes)
        {
            var text = Encoding.UTF8.GetBytes(Spans.PadRight(bytes));
            HttpContent content = announced ? new ByteArrayContent(text) : new StreamContent(new Unseekable(text));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return content;
        }

        Assert.Equal(HttpStatusCode.Accepted, (await app.Client().PostAsync("/api/v1/telemetry/traces", Body(TelemetryRelay.MaxBytes), Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await app.Client().PostAsync("/api/v1/telemetry/traces", Body(TelemetryRelay.MaxBytes + 1), Cancel)).StatusCode);
    }

    private sealed class Unseekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Theory]
    [InlineData(200, HttpStatusCode.Accepted)]
    [InlineData(400, HttpStatusCode.BadRequest)]
    [InlineData(413, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(302, HttpStatusCode.ServiceUnavailable)]
    [InlineData(401, HttpStatusCode.ServiceUnavailable)]
    [InlineData(404, HttpStatusCode.ServiceUnavailable)]
    [InlineData(429, HttpStatusCode.ServiceUnavailable)]
    [InlineData(500, HttpStatusCode.ServiceUnavailable)]
    public async Task What_the_collector_says_becomes_send_again_or_forget_it(int collector, HttpStatusCode answer)
    {
        using var app = new TestApp(settings: On());
        _collector.Answer = request =>
        {
            request.HttpContext.Response.Headers.Location = "https://elsewhere.example.com/";
            return Results.Text("collector-7 at 10.1.2.3 says no", statusCode: collector);
        };
        var response = await app.Client().PostAsync("/api/v1/telemetry/traces", Json(Spans), Cancel);
        Assert.Equal(answer, response.StatusCode);
        Assert.DoesNotContain("collector", await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task The_collectors_address_is_told_to_nobody()
    {
        // Nobody listens on the discard port, so everything that can be said about a failure is said here.
        using var app = new TestApp(web: WebTests.Fixture, kestrel: true, settings: new() { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:9/private-path", ["OTEL_EXPORTER_OTLP_HEADERS"] = "authorization=collector-key" });
        var client = app.Client();
        List<HttpResponseMessage> answers = [await client.PostAsync("/api/v1/telemetry/traces", Json(Spans), Cancel), await client.PostAsync("/api/v1/telemetry/logs", Json(LogLines), Cancel)];
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode));
        foreach (var path in new[] { "/", "/api/v1/info", "/.well-known/oauth-protected-resource", "/healthz", "/readyz", "/map/style/dark.json", "/api/v1/nothing", "/api/v1/telemetry/traces" })
        {
            answers.Add(await client.GetAsync(path, Cancel));
        }
        foreach (var answer in answers)
        {
            var everything = $"{answer}\n{await answer.Content.ReadAsStringAsync(Cancel)}".Replace(client.BaseAddress!.Authority, "");
            Assert.DoesNotContain("private-path", everything);
            Assert.DoesNotContain("localhost:9", everything);
            Assert.DoesNotContain("collector-key", everything);
        }
        Assert.DoesNotContain("private-path", app.Logs.Text);
        Assert.DoesNotContain("localhost:9", app.Logs.Text);
        Assert.DoesNotContain("collector-key", app.Logs.Text);
        Assert.Contains("could not be passed on: HttpRequestException", app.Logs.Text);
    }

    /// <summary>A span ends a moment after its response has arrived.</summary>
    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25, Cancel);
    }

    // ------------------------------------------------------------ what the server records about itself

    [Theory]
    [InlineData(null, "planetime-server")]
    [InlineData("my-radar", "my-radar")]
    public async Task It_sends_protobuf_over_http_under_its_own_name_unless_told_otherwise(string? set, string name)
    {
        using var app = new TestApp(settings: set is null ? On() : On(("OTEL_SERVICE_NAME", set)));
        await app.Client().GetStringAsync("/api/v1/info", Cancel);
        await UntilAsync(() => app.Services.GetRequiredService<TracerProvider>().ForceFlush() && _collector.Received.Any(request => request.Path == "/v1/traces"));
        var sent = Assert.Single(_collector.Received, request => request.Path == "/v1/traces");
        Assert.Equal("application/x-protobuf", sent.Headers.ContentType);
        Assert.Contains(name, sent.Text);
        Assert.Contains("service.version", sent.Text);
    }

    private sealed class Recorded
    {
        public List<Activity> Spans { get; } = [];
        public List<Metric> Metrics { get; } = [];
        public List<LogRecord> Logs { get; } = [];

        public void AddTo(IServiceCollection services)
        {
            services.ConfigureOpenTelemetryTracerProvider(traces => traces.AddInMemoryExporter(Spans));
            services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(Metrics));
            services.ConfigureOpenTelemetryLoggerProvider(logs => logs.AddInMemoryExporter(Logs));
        }

        public static void Flush(TestApp app)
        {
            app.Services.GetRequiredService<TracerProvider>().ForceFlush();
            app.Services.GetRequiredService<MeterProvider>().ForceFlush();
            app.Services.GetRequiredService<LoggerProvider>().ForceFlush();
        }

        /// <summary>Every name and value that was exported, one to a line.</summary>
        public IEnumerable<string> Everything()
        {
            foreach (var span in Spans)
            {
                yield return $"span {span.DisplayName} | {span.OperationName} | {span.StatusDescription} | {span.TraceStateString}";
                foreach (var tag in span.TagObjects) yield return Pair(tag);
                foreach (var added in span.Events) yield return $"event {added.Name} {string.Join(' ', added.Tags.Select(Pair))}";
                foreach (var link in span.Links) yield return $"link {link.Context.TraceState} {string.Join(' ', (link.Tags ?? []).Select(Pair))}";
            }
            foreach (var metric in Metrics)
            {
                yield return $"metric {metric.Name} {metric.Description} {metric.MeterName}";
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    List<string> tags = [];
                    foreach (var tag in point.Tags) tags.Add(Pair(tag));
                    _lines.AddRange(tags);
                }
            }
            foreach (var line in _lines) yield return line;
            foreach (var log in Logs)
            {
                yield return $"log {log.CategoryName} | {log.Body} | {log.FormattedMessage} | {log.Exception} | {log.EventId}";
                foreach (var tag in log.Attributes ?? []) yield return Pair(tag);
            }
        }

        private readonly List<string> _lines = [];

        private static string Pair(KeyValuePair<string, object?> tag) => $"{tag.Key}={(tag.Value is IEnumerable list and not string ? string.Join(",", list.Cast<object>()) : Convert.ToString(tag.Value, CultureInfo.InvariantCulture))}";
    }

    [Fact]
    public async Task Nothing_says_where_anybody_looked_or_for_what()
    {
        // Real servers and real HTTP clients: the clients are what writes addresses into telemetry.
        await using var sources = await LocalServer.StartAsync();
        var recorded = new Recorded();
        using var app = new TestApp(oidc: true, fakeNet: false, services: recorded.AddTo, settings: On(
            ("Feeds:Sources:0:BaseUrl", sources.Url + "/sky"), ("Feeds:Sources:0:ApiKey", "feeder-key"), ("Feeds:Sources:0:RequestsPerDay", "500"),
            ("Routes:UrlTemplate", sources.Url + "/routes/{folder}/{airline}-{part}.csv"), ("Photos:ApiUrl", sources.Url + "/commons"), ("Logos:UrlTemplate", sources.Url + "/logos/{icao}.png"), ("Liveries:SiteUrl", sources.Url + "/drawings/"),
            ("Swim:Url", sources.Url + "/swim"), ("Swim:Only", "false"), ("Logging:LogLevel:Default", "Trace"), ("Logging:LogLevel:Microsoft", "Trace"), ("Logging:LogLevel:System", "Trace")));
        var broken = false;
        sources.Answer = request => broken ? Results.Text("<nonsense DAL2824 at 39.2234>", "application/json") : request.Path.ToString() switch
        {
            var path when path.StartsWith("/sky/", StringComparison.Ordinal) => Results.Text($$"""{"ac":[{{Sky.Delta2824}}],"now":{{app.Clock.Ms}}}""", "application/json"),
            var path when path.StartsWith("/routes/", StringComparison.Ordinal) => Results.Text(RoutesTests.Delta, "text/plain"),
            "/drawings/n3764d" => Results.Text(LiveryTests.Page(source: "", image: """<img class="grand" src="/img/n3764d.webp" width="1280" height="318">"""), "text/html"),
            "/swim/v1/status" => Results.Text($$$"""{"now":{{{app.Clock.Ms}}},"feeds":{"sfdps":{"messages":1,"bytes":1,"last":1}},"aircraft":1}""", "application/json"),
            var path when path.StartsWith("/swim/v1/", StringComparison.Ordinal) => Results.Text("""{"plan":{"origin":"KMCO","destination":"KCVG"}}""", "application/json"),
            _ => Results.StatusCode(503),
        };

        var token = app.IdentityProvider.Token();
        var client = app.Client(token);
        client.DefaultRequestHeaders.TryAddWithoutValidation("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");
        client.DefaultRequestHeaders.TryAddWithoutValidation("tracestate", "app=zz-tracestate");
        client.DefaultRequestHeaders.TryAddWithoutValidation("baggage", "where=zz-baggage");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "zz-agent");

        async Task LookAround()
        {
            foreach (var path in new[]
            {
                "/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", "/api/v1/aircraft/a44cfd", "/api/v1/aircraft/A44CFD/photo", "/api/v1/airlines/DAL/logo", "/api/v1/photos/98765432109",
                "/api/v1/aircraft/a44cfd/livery", "/api/v1/liveries/n3764d", "/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6&known=true",
                "/api/v1/search?q=delta%202824", "/api/v1/search?q=UAL7531", "/api/v1/search?q=N9753Z", "/api/v1/search?q=zzwords", "/api/v1/zz-unknown/a44cfd", "/api/v1/aircraft?bbox=zzwords", "/settings/zz-page",
            })
            {
                await client.GetAsync(path, Cancel);
            }
        }

        await LookAround();
        broken = true;
        app.Clock.Pass(TimeSpan.FromMinutes(5));
        await LookAround();
        // And with nobody answering at all.
        app.Clock.Pass(TimeSpan.FromMinutes(5));
        await sources.DisposeAsync();
        await LookAround();

        // The sources were asked about all of this, so there was something to hide. Nobody's trace went along.
        var asked = string.Join('\n', sources.Received.Select(request => request.Path));
        Assert.All(["/sky/v3/lat/39", "/sky/v2/callsign/UAL7531", "/sky/v2/registration/N9753Z", "/routes/D/DAL-all.csv", "/logos/DAL.png", "/drawings/n3764d", "/img/n3764d.webp", "/swim/v2/point/39", "/swim/v1/flight/DAL2824"], path => Assert.Contains(path, asked));
        Assert.All(sources.Received, request => Assert.DoesNotContain(request.Headers.Keys, key => key.ToLowerInvariant() is "traceparent" or "tracestate" or "baggage" or "correlation-context"));

        Recorded.Flush(app);
        var lines = recorded.Everything().ToList();
        Assert.NotEmpty(recorded.Spans);
        Assert.NotEmpty(recorded.Metrics);
        Assert.NotEmpty(recorded.Logs);

        string[] secrets =
        [
            "a44cfd", "DAL2824", "DL2824", "2824", "N3764D", "UAL7531", "7531", "N9753Z", "9753", "39.2", "-84.6", "-85.2", "38.7", "39.6", "bbox=", "98765432109",
            "zzwords", "zz-unknown", "zz-page", "zz-tracestate", "zz-baggage", "zz-agent", "feeder-key", token, "someone", "DAL", "/v2/", "/v3/", "/routes/", "/v1/flight", "/drawings", "/img/", "Team USA", "127.0.0.1", "localhost",
        ];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
            // And in the bytes that really went out.
            Assert.DoesNotContain(_collector.Received.Where(request => request.Headers.ContentType == "application/x-protobuf"), request => request.Text.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }

        // What is left still answers an operator's questions.
        Assert.Contains("http.route=/api/v1/aircraft/{hex}", lines);
        Assert.Contains(recorded.Spans, span => span.DisplayName == "GET /api/v1/search" && span.ParentSpanId.ToHexString() == "b7ad6b7169203331");
        Assert.All(["GET feed", "GET routes", "GET swim", "GET commons", "GET logos", "GET liveries", "feed.request"], name => Assert.Contains(recorded.Spans, span => span.DisplayName == name));
        Assert.All(
            ["planetime.source=adsb.fi", "planetime.kind=area", "planetime.kind=callsign", "planetime.outcome=ok", "planetime.outcome=failed", "planetime.outcome=refused", "planetime.cache=routes", "planetime.cache=photos", "planetime.cache=liveries", "planetime.result=miss", "planetime.result=hit", "planetime.state=live", "planetime.state=down"],
            pair => Assert.Contains(pair, lines));
        Assert.All(
            ["planetime.feed.requests", "planetime.feed.age", "planetime.feed.allowance", "planetime.feed.allowance.limit", "planetime.swim.messages", "planetime.swim.age", "planetime.swim.aircraft", "planetime.cache.lookups", "http.server.request.duration", "http.client.request.duration"],
            name => Assert.Contains(recorded.Metrics, metric => metric.Name == name));
        Assert.Contains(recorded.Logs, log => log.FormattedMessage?.StartsWith("adsb.fi could not be read: JsonException. Next try in ", StringComparison.Ordinal) == true);
        Assert.Contains(recorded.Logs, log => log.FormattedMessage?.StartsWith("A photo could not be looked up: ", StringComparison.Ordinal) == true);
        Assert.Contains(lines, line => line.StartsWith("event exception exception.message= exception.stacktrace=System.Net.Http.HttpRequestException", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_says_which_aircraft_was_opened_and_asked_for_by_its_address()
    {
        await using var sources = await LocalServer.StartAsync();
        var recorded = new Recorded();
        using var app = new TestApp(fakeNet: false, services: recorded.AddTo, settings: On(
            ("Feeds:Sources:0:BaseUrl", sources.Url + "/sky"), ("Logging:LogLevel:Default", "Trace"), ("Logging:LogLevel:Microsoft", "Trace"), ("Logging:LogLevel:System", "Trace")));
        var broken = false;
        sources.Answer = _ => broken ? Results.Text("<nonsense DAL2824>") : Results.Text($$"""{"ac":[{{Sky.Delta2824}}],"now":{{app.Clock.Ms}}}""", "application/json");
        await app.Client().GetAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", Cancel);
        foreach (var fails in new[] { false, true })
        {
            broken = fails;
            app.Clock.Pass(TimeSpan.FromMinutes(2));
            (await app.Client().GetAsync("/api/v1/aircraft/a44cfd", Cancel)).EnsureSuccessStatusCode();
        }
        Assert.Equal(2, sources.Received.Count(request => request.Path == "/sky/v2/hex/a44cfd"));

        Recorded.Flush(app);
        var lines = recorded.Everything().ToList();
        Assert.Contains("planetime.kind=hex", lines);
        Assert.Contains("planetime.outcome=failed", lines);
        foreach (var secret in new[] { "a44cfd", "2824", "N3764D", "39.2", "-84.6", "/v2/", "/hex/", "127.0.0.1" }) Assert.DoesNotContain(lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
        // On the console only ASP.NET has it, which logs each request when it is asked to trace everything.
        var told = app.Logs.Text.Split('\n').Where(line => line.Contains("a44cfd", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(told);
        Assert.All(told, line => Assert.Contains("/api/v1/aircraft/", line));
    }

    [Fact]
    public async Task What_the_server_asks_for_by_itself_is_counted_and_leaves_no_spans()
    {
        await using var sources = await LocalServer.StartAsync();
        var recorded = new Recorded();
        using var app = new TestApp(fakeNet: false, services: recorded.AddTo, settings: On(
            ("Feeds:Sources:0:BaseUrl", sources.Url + "/sky"), ("Feeds:Sources:0:MinIntervalMs", "1"), ("Feeds:World:Enabled", "true"), ("Feeds:World:IntervalMs", "1"),
            ("Logging:LogLevel:Default", "Trace"), ("Logging:LogLevel:Microsoft", "Trace"), ("Logging:LogLevel:System", "Trace")));
        sources.Answer = _ =>
        {
            app.Clock.Pass(0.1);
            return sources.Received.Count < 20 ? Results.Text($$"""{"ac":[{{Sky.Delta2824}}],"now":{{app.Clock.Ms}}}""", "application/json") : Results.Text("<nonsense DAL2824>");
        };
        app.Client();
        await UntilAsync(() => app.Logs.Text.Contains("could not be read", StringComparison.Ordinal));
        Recorded.Flush(app);
        var lines = recorded.Everything().ToList();
        Assert.Equal(20, sources.Received.Count);
        Assert.Empty(recorded.Spans);
        Assert.Contains("planetime.kind=area", lines);
        Assert.Contains("planetime.outcome=failed", lines);
        Assert.Contains(recorded.Logs, log => log.FormattedMessage?.StartsWith("adsb.fi could not be read: JsonException.", StringComparison.Ordinal) == true);
        foreach (var secret in new[] { "a44cfd", "2824", "N3764D", "39.2", "-84.6", "/v3/", "/lat/", "127.0.0.1" }) Assert.DoesNotContain(lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Files_health_checks_and_the_relay_leave_no_spans()
    {
        var recorded = new Recorded();
        using var app = new TestApp(web: WebTests.Fixture, settings: On(), services: recorded.AddTo);
        foreach (var path in new[] { "/", "/favicon.ico", "/_expo/static/js/web/index-0123abcd.js", "/healthz", "/readyz", "/map/sprites/planetime.json", "/map/glyphs/Inter%20Medium/0-255.pbf" })
        {
            (await app.Client().GetAsync(path, Cancel)).EnsureSuccessStatusCode();
        }
        await app.Client().PostAsync("/api/v1/telemetry/traces", Json(Spans), Cancel);
        await app.Client().GetAsync("/api/v1/info", Cancel);
        await UntilAsync(() => recorded.Spans.Count > 0);
        Recorded.Flush(app);
        Assert.Equal("GET /api/v1/info", Assert.Single(recorded.Spans).DisplayName);
        Assert.DoesNotContain(recorded.Everything(), line => line.Contains("healthz", StringComparison.Ordinal) || line.Contains("http.route=/api/v1/telemetry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_exception_goes_out_without_what_it_said()
    {
        var recorded = new Recorded();
        using var app = new TestApp(settings: On(), services: services =>
        {
            recorded.AddTo(services);
            services.AddSingleton<TimeProvider>(new Failing());
        });
        Assert.Equal(HttpStatusCode.InternalServerError, (await app.Client().GetAsync("/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6", Cancel)).StatusCode);
        Recorded.Flush(app);
        var lines = recorded.Everything().ToList();
        Assert.Contains("exception.type=System.InvalidTimeZoneException", lines);
        Assert.Contains(lines, line => line.StartsWith("exception.stacktrace=", StringComparison.Ordinal) && line.Contains("LiveFeed"));
        Assert.DoesNotContain(lines, line => line.Contains("38.7", StringComparison.Ordinal));
    }

    /// <summary>A clock that stops working only once somebody looks at the sky: the server asks for the time as it starts, too.</summary>
    private sealed class Failing : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new StackTrace().ToString().Contains("LookAsync", StringComparison.Ordinal)
            ? throw new InvalidTimeZoneException("Nobody knows what time it is at 38.7,-84.0")
            : new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
