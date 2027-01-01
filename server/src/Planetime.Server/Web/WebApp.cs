using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;
using Planetime.Server.Auth;
using Planetime.Server.Map;

namespace Planetime.Server.Web;

/// <summary>
/// The web version of the app: static files from <c>wwwroot</c>, on the API's own origin. They are public, because
/// they have to load before anyone can sign in, and they hold no data. Without an <c>index.html</c> there is no
/// web app and this server is the API alone.
/// </summary>
public static class WebApp
{
    private const string Page = "index.html";

    public static void UseWebFiles(this WebApplication app)
    {
        if (!HasPage(app)) return;
        var policy = Policy(app);
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                Protect(context.Context.Response, policy);
                if (context.Context.Features.Get<IHttpMetricsTagsFeature>() is { } metrics) metrics.MetricsDisabled = true;
                // Expo puts a hash in these names, so a changed file is a new address. Everything else has to be asked about.
                var hashed = context.Context.Request.Path.StartsWithSegments("/_expo") || context.Context.Request.Path.StartsWithSegments("/assets");
                context.Context.Response.Headers.CacheControl = hashed ? "public, max-age=31536000, immutable" : "no-cache";
            },
        });
    }

    /// <summary>Every path the app's own router may know answers with the page. Names of missing files stay a 404.</summary>
    public static void MapWebApp(this WebApplication app)
    {
        // Registered whether or not there is a page, so that a mistyped API address never answers with HTML.
        app.Map("/api/{**rest}", Missing).AllowAnonymous();
        app.Map("/.well-known/{**rest}", Missing).AllowAnonymous();
        // What matches nothing at all would otherwise meet the fallback policy, and a missing file would ask people to sign in.
        app.MapFallback("{**path}", Missing).AllowAnonymous();
        if (!HasPage(app)) return;

        var policy = Policy(app);
        app.MapFallback("{*path:nonfile}", (HttpResponse response, IWebHostEnvironment environment) =>
        {
            var page = environment.WebRootFileProvider.GetFileInfo(Page);
            Protect(response, policy);
            response.Headers.CacheControl = "no-cache";
            return Results.File(page.CreateReadStream(), "text/html; charset=utf-8", lastModified: page.LastModified);
        }).WithMetadata(new HttpMethodMetadata(["GET", "HEAD"])).AllowAnonymous().DisableHttpMetrics();
    }

    private static IResult Missing() => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "There is nothing at this address.");

    private static bool HasPage(WebApplication app) => app.Environment.WebRootFileProvider.GetFileInfo(Page) is { Exists: true, IsDirectory: false };

    private static string Policy(WebApplication app) => ContentSecurityPolicy.For(
        app.Services.GetRequiredService<AuthOptions>(), app.Services.GetRequiredService<MapOptions>(),
        app.Services.GetRequiredService<ServerOptions>(), app.Services.GetRequiredService<WebOptions>());

    private static void Protect(HttpResponse response, string policy)
    {
        response.Headers.ContentSecurityPolicy = policy;
        response.Headers.XFrameOptions = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.XContentTypeOptions = "nosniff";
    }
}
