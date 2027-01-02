using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Planetime.Server.Tests;

public sealed class AuthTests
{
    private const string Look = "/api/v1/aircraft?bbox=-85.2,38.7,-84.0,39.6";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Everything that answers without a token. A route that is not in this list and lets anyone in fails the test below.</summary>
    private static readonly string[] Public =
    [
        "/healthz", "/readyz", "/api/v1/info", "/.well-known/oauth-protected-resource",
        "/map/style/{theme}.json", "/map/glyphs/{fontstack}/{range}.pbf", "/map/sprites/{file}", "/map/airports.geojson", "/map/runways.geojson",
        // Answers 404 whatever is asked, and the web app's page.
        "/api/{**rest}", "/.well-known/{**rest}", "{**path}", "{*path:nonfile}",
    ];

    [Fact]
    public async Task Every_route_is_closed_unless_it_is_on_the_list()
    {
        using var app = new TestApp(oidc: true, web: WebTests.Fixture);
        var client = app.Client();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.True(routes.Count >= 15);

        var open = routes.Where(route => route.Metadata.GetMetadata<IAllowAnonymous>() is not null).Select(route => route.RoutePattern.RawText!).ToHashSet();
        Assert.Equal(Public.Order(), open.Order());

        // What the metadata says is also what happens.
        var closed = routes.Select(route => route.RoutePattern.RawText!).Where(route => !open.Contains(route)).ToList();
        Assert.Equal(
            ["/api/v1/aircraft", "/api/v1/aircraft/{hex}", "/api/v1/aircraft/{hex}/livery", "/api/v1/aircraft/{hex}/photo", "/api/v1/airlines/{icao}/logo", "/api/v1/corridors", "/api/v1/liveries/{id}", "/api/v1/photos/{id:long}", "/api/v1/search", "/api/v1/telemetry/logs", "/api/v1/telemetry/traces"],
            closed.Order());
        foreach (var route in closed)
        {
            var method = route.StartsWith("/api/v1/telemetry/", StringComparison.Ordinal) ? HttpMethod.Post : HttpMethod.Get;
            var response = await client.SendAsync(new HttpRequestMessage(method, route.Replace("{hex}", "a44cfd").Replace("{icao}", "DAL").Replace("{id:long}", "1")), Cancel);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        Assert.Empty(app.Feed.Asked);
    }

    [Fact]
    public async Task A_valid_token_gets_in()
    {
        using var app = new TestApp(oidc: true);
        Assert.Equal(HttpStatusCode.OK, (await app.Client(app.IdentityProvider.Token()).GetAsync(Look, Cancel)).StatusCode);
    }

    [Fact]
    public async Task Without_a_token_the_answer_says_where_to_sign_in()
    {
        using var app = new TestApp(oidc: true);
        var response = await app.Client().GetAsync(Look, Cancel);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer resource_metadata=\"https://planetime.example.com/.well-known/oauth-protected-resource\"", response.Headers.WwwAuthenticate.ToString());
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var metadata = JsonDocument.Parse(await app.Client().GetStringAsync("/.well-known/oauth-protected-resource", Cancel)).RootElement;
        Assert.Equal("https://planetime.example.com", metadata.GetProperty("resource").GetString());
        Assert.Equal(FakeIdentityProvider.Issuer, metadata.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal("header", metadata.GetProperty("bearer_methods_supported")[0].GetString());
    }

    public static TheoryData<string, Func<FakeIdentityProvider, string>> BadTokens => new()
    {
        { "for another application", provider => provider.Token(audience: "another-app") },
        { "expired", provider => provider.Token(validFor: TimeSpan.FromMinutes(-5)) },
        { "from another issuer", provider => provider.Token(issuer: "https://evil.example.com/") },
        { "signed with another key", provider => provider.Token(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" }) },
        { "not a token", _ => "nonsense" },
        { "unsigned", _ => "eyJhbGciOiJub25lIn0.eyJzdWIiOiJzb21lb25lIiwiYXVkIjoicGxhbmV0aW1lLWNsaWVudCJ9." }, // gitleaks:allow (a token made to be refused)
    };

    [Theory]
    [MemberData(nameof(BadTokens), DisableDiscoveryEnumeration = true)]
    public async Task A_token_is_refused_when_it_is(string reason, Func<FakeIdentityProvider, string> token)
    {
        using var app = new TestApp(oidc: true);
        var value = token(app.IdentityProvider);
        var response = await app.Client(value).GetAsync(Look, Cancel);
        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, reason);
        Assert.StartsWith("Bearer error=\"invalid_token\", resource_metadata=", response.Headers.WwwAuthenticate.ToString());
        Assert.DoesNotContain(value, app.Logs.Text);
    }

    [Fact]
    public async Task A_required_group_keeps_everyone_else_out()
    {
        using var app = new TestApp(oidc: true, settings: new() { ["Auth:RequiredGroup"] = "flyers" });
        Assert.Equal(HttpStatusCode.OK, (await app.Client(app.IdentityProvider.Token(groups: ["others", "flyers"])).GetAsync(Look, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client(app.IdentityProvider.Token(groups: ["others"])).GetAsync(Look, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client(app.IdentityProvider.Token()).GetAsync(Look, Cancel)).StatusCode);
    }

    [Fact]
    public async Task Any_one_of_several_groups_is_enough()
    {
        using var app = new TestApp(oidc: true, settings: new() { ["Auth:RequiredGroup"] = "flyers, tower Admins" });
        Assert.Equal(HttpStatusCode.OK, (await app.Client(app.IdentityProvider.Token(groups: ["flyers"])).GetAsync(Look, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Client(app.IdentityProvider.Token(groups: ["tower Admins"])).GetAsync(Look, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client(app.IdentityProvider.Token(groups: ["tower", "Admins"])).GetAsync(Look, Cancel)).StatusCode);
    }

    [Fact]
    public async Task The_audience_can_be_set()
    {
        using var app = new TestApp(oidc: true, settings: new() { ["Auth:Audience"] = "planetime-api" });
        Assert.Equal(HttpStatusCode.OK, (await app.Client(app.IdentityProvider.Token(audience: "planetime-api")).GetAsync(Look, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client(app.IdentityProvider.Token()).GetAsync(Look, Cancel)).StatusCode);
    }

    [Theory]
    [InlineData("", "Auth:Mode is not set")]
    [InlineData("maybe", "must be None or Oidc")]
    [InlineData("Oidc", "Auth:Authority")]
    public void It_does_not_start_without_a_decision(string mode, string message)
    {
        using var app = new TestApp(settings: new() { ["Auth:Mode"] = mode });
        Assert.Contains(message, Assert.ThrowsAny<InvalidOperationException>(() => app.Client()).Message);
    }

    [Fact]
    public async Task An_open_server_says_so_in_its_log()
    {
        using var app = new TestApp();
        var info = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/info", Cancel)).RootElement.GetProperty("auth");
        Assert.Equal("none", info.GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, info.GetProperty("issuer").ValueKind);
        Assert.Contains("everyone who can reach this server can use it", app.Logs.Text);
    }

    [Fact]
    public async Task Info_says_how_to_sign_in()
    {
        using var app = new TestApp(oidc: true, settings: new() { ["Auth:Scopes"] = "openid groups" });
        var info = JsonDocument.Parse(await app.Client().GetStringAsync("/api/v1/info", Cancel)).RootElement.GetProperty("auth");
        Assert.Equal(("oidc", FakeIdentityProvider.Issuer, "planetime-client"), (info.GetProperty("mode").GetString(), info.GetProperty("issuer").GetString(), info.GetProperty("clientId").GetString()));
        Assert.Equal(["openid", "groups"], info.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetString()));
    }
}
