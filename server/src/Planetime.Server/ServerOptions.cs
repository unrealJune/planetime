namespace Planetime.Server;

/// <summary>The <c>Server</c> section, and <c>DATA_DIR</c>.</summary>
public sealed record ServerOptions
{
    /// <summary>Where the app reaches this server, e.g. <c>https://planetime.example.com</c>. Empty uses the address of each request.</summary>
    public string PublicUrl { get; init; } = "";

    /// <summary>An address to give the services this server asks, in its User-Agent. Empty sends none.</summary>
    public string Contact { get; init; } = "";

    /// <summary>The one place this server writes.</summary>
    public string DataDir { get; init; } = "/data";

    public string UserAgent => $"Planetime/{Version[..Version.LastIndexOf('.')]} (self-hosted flight viewer{(Contact == "" ? "" : "; " + Contact)})";

    public static string Version { get; } = typeof(ServerOptions).Assembly.GetName().Version!.ToString(3);

    public static ServerOptions Load(IConfiguration config) => new()
    {
        PublicUrl = (config["Server:PublicUrl"] ?? "").Trim().TrimEnd('/'),
        Contact = (config["Server:Contact"] ?? "").Trim(),
        DataDir = Path.GetFullPath(config["DATA_DIR"] is { Length: > 0 } dir ? dir : "/data"),
    };

    /// <summary>The address this request reached the server at, without a trailing slash.</summary>
    public string BaseUrl(HttpRequest request) => PublicUrl != "" ? PublicUrl : $"{request.Scheme}://{request.Host}{request.PathBase}";
}
