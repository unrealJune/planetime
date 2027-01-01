using System.Net;
using Planetime.Server.Auth;
using Planetime.Server.Map;
using Planetime.Server.Web;

namespace Planetime.Server.Tests;

public sealed class WebTests
{
    internal static readonly Dictionary<string, string> Fixture = new()
    {
        ["index.html"] = "<!doctype html><title>Planetime</title>",
        ["favicon.ico"] = "icon",
        ["_expo/static/js/web/index-0123abcd.js"] = "void 0",
        ["assets/fonts/Inter.0123abcd.ttf"] = "font",
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static string Header(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : "";

    private static void HasPageHeaders(HttpResponseMessage response)
    {
        Assert.StartsWith("default-src 'self'; script-src 'self';", Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/signed-in?code=abc&state=def")]
    [InlineData("/aircraft/a44cfd")]
    [InlineData("/settings/")]
    public async Task Every_page_of_the_app_is_the_page_even_before_signing_in(string path)
    {
        using var app = new TestApp(oidc: true, web: Fixture);
        var page = await app.Client().GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(Fixture["index.html"], await page.Content.ReadAsStringAsync(Cancel));
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", Header(page, "Cache-Control"));
        Assert.Empty(Header(page, "Set-Cookie"));
        HasPageHeaders(page);
        // A sign-in code comes back in the address, so addresses stay out of the log.
        Assert.DoesNotContain("code=abc", app.Logs.Text);
    }

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/")]
    [InlineData("/api/v1/nothing")]
    [InlineData("/api/v2/aircraft")]
    [InlineData("/.well-known/openid-configuration")]
    public async Task An_unknown_address_of_the_API_is_never_the_page(string path)
    {
        using var app = new TestApp(oidc: true, web: Fixture);
        var response = await app.Client().GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/_expo/static/js/web/index-0123abcd.js", "public, max-age=31536000, immutable")]
    [InlineData("/assets/fonts/Inter.0123abcd.ttf", "public, max-age=31536000, immutable")]
    [InlineData("/favicon.ico", "no-cache")]
    public async Task Only_hashed_files_are_kept_for_good(string path, string cache)
    {
        using var app = new TestApp(oidc: true, web: Fixture);
        var file = await app.Client().GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal(cache.Split(", ").Order(), Header(file, "Cache-Control").Split(", ").Order());
        HasPageHeaders(file);
    }

    [Theory]
    [InlineData("/_expo/static/js/web/index-from-last-week.js")]
    [InlineData("/assets/gone.png")]
    [InlineData("/..%2Fdata%2Fledger.json")]
    [InlineData("/%2e%2e/appsettings.json")]
    [InlineData("/appsettings.json")]
    public async Task A_missing_file_is_a_404_that_nobody_keeps(string path)
    {
        using var app = new TestApp(oidc: true, web: Fixture);
        var response = await app.Client().GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("immutable", Header(response, "Cache-Control"));
    }

    [Fact]
    public async Task Without_web_files_this_is_the_API_alone()
    {
        using var app = new TestApp(oidc: true);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/signed-in", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/api/v1/info", Cancel)).StatusCode);
    }

    [Fact]
    public async Task The_policy_comes_from_configuration_and_not_from_the_request()
    {
        using var app = new TestApp(oidc: true, web: Fixture, settings: new() { ["Map:TilesUrl"] = "https://tiles.example.com/{z}/{x}/{y}.pbf" });
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "evil.example.com";
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "evil.example.com");
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");
        var policy = Directives(Header(await app.Client().SendAsync(request, Cancel), "Content-Security-Policy"));
        Assert.Equal("'self' https://auth.example.com https://tiles.example.com", policy["connect-src"]);
        Assert.Equal("'self'", policy["script-src"]);
        Assert.Equal("'self' blob:", policy["worker-src"]);
        Assert.Equal("'self' blob: data:", policy["img-src"]);
        Assert.Equal("'none'", policy["frame-ancestors"]);
        Assert.Equal("'none'", policy["object-src"]);
        Assert.Equal("'none'", policy["base-uri"]);
    }

    [Fact]
    public void Further_hosts_are_named_once_and_by_origin_only()
    {
        var none = new AuthOptions { Mode = AuthMode.None, Authority = "https://unused.example.com/" };
        var policy = Directives(ContentSecurityPolicy.For(
            none, new MapOptions { TilesUrl = "https://planetime.example.com:8443/tiles/{z}/{x}/{y}.pbf" },
            new ServerOptions { PublicUrl = "https://planetime.example.com:8443" }, new WebOptions { ConnectTo = ["https://token.example.com/oauth"] }));
        Assert.Equal("'self' https://planetime.example.com:8443 https://token.example.com", policy["connect-src"]);

        Assert.Throws<InvalidOperationException>(() => ContentSecurityPolicy.For(none, new MapOptions(), new ServerOptions(), new WebOptions { ConnectTo = ["*; script-src *"] }));
    }

    private static Dictionary<string, string> Directives(string policy) =>
        policy.Split("; ").Select(directive => directive.Split(' ', 2)).ToDictionary(parts => parts[0], parts => parts[1]);

    [Fact]
    public async Task Other_origins_get_no_permission()
    {
        using var app = new TestApp(web: Fixture);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/info");
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");
        Assert.Empty(Header(await app.Client().SendAsync(request, Cancel), "Access-Control-Allow-Origin"));
    }
}
