using Planetime.Server.Auth;
using Planetime.Server.Map;

namespace Planetime.Server.Web;

/// <summary>The <c>Web</c> section.</summary>
public sealed record WebOptions
{
    /// <summary>
    /// Further origins the web app may connect to. Needed only when the identity provider answers token requests
    /// from another host than its issuer's, as Google does.
    /// </summary>
    public List<string> ConnectTo { get; init; } = [];
}

/// <summary>What a page served from here may load. Put together once from configuration, never from anything a request says.</summary>
public static class ContentSecurityPolicy
{
    public static string For(AuthOptions auth, MapOptions map, ServerOptions server, WebOptions web)
    {
        string?[] named =
        [
            auth.Mode == AuthMode.Oidc ? Origin(auth.Authority) : null,
            Origin(map.TilesUrl),
            // The style names its glyphs and sprites by this server's public address, when it has one.
            Origin(server.PublicUrl),
            .. web.ConnectTo.Select(Origin),
        ];
        var connect = string.Join(' ', named.OfType<string>().Distinct().Prepend("'self'"));
        return string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            // react-native-web writes its styles into the page as it runs.
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' blob: data:",
            "font-src 'self' data:",
            $"connect-src {connect}",
            // MapLibre starts its workers from a blob.
            "worker-src 'self' blob:",
            "object-src 'none'",
            "base-uri 'none'",
            "form-action 'self'",
            "frame-ancestors 'none'");
    }

    /// <summary>Scheme, host and port. A tile URL's <c>{z}/{x}/{y}</c> sits in the path, so it does no harm.</summary>
    private static string? Origin(string url) => url == "" ? null
        : Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme is "https" or "http" ? address.GetLeftPart(UriPartial.Authority)
        : throw new InvalidOperationException($"\"{url}\" is not a full http(s) URL, so the web app's security policy cannot name it.");
}
