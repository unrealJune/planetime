namespace Planetime.Server.Auth;

public enum AuthMode { None, Oidc }

/// <summary>The <c>Auth</c> section. There is no default mode: an open server has to be somebody's decision.</summary>
public sealed record AuthOptions
{
    public required AuthMode Mode { get; init; }

    /// <summary>The identity provider's issuer, e.g. <c>https://auth.example.com/application/o/planetime/</c>.</summary>
    public string Authority { get; init; } = "";

    /// <summary>The public client the apps sign in as.</summary>
    public string ClientId { get; init; } = "";

    /// <summary>Who an access token has to be for. The client id when not set, which is what authentik puts there.</summary>
    public IReadOnlyList<string> Audiences { get; init; } = [];
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>When set, only people in one of these groups get in. Commas separate them: a group's name may have spaces.</summary>
    public IReadOnlyList<string> RequiredGroups { get; init; } = [];
    public string GroupsClaim { get; init; } = "groups";

    public static AuthOptions Load(IConfiguration config)
    {
        var section = config.GetSection("Auth");
        string Text(string key, string fallback = "") => section[key]?.Trim() is { Length: > 0 } value ? value : fallback;

        var mode = Text("Mode").ToLowerInvariant() switch
        {
            "none" => AuthMode.None,
            "oidc" => AuthMode.Oidc,
            "" => throw new InvalidOperationException(
                "Auth:Mode is not set. Set Auth__Mode=Oidc with Auth__Authority and Auth__ClientId to require sign-in, or Auth__Mode=None to let everyone who can reach this server use it."),
            var other => throw new InvalidOperationException($"Auth:Mode must be None or Oidc, got \"{other}\"."),
        };

        var clientId = Text("ClientId");
        var audiences = List(section, "Audiences") is { Count: > 0 } several ? several : List(section, "Audience");
        var options = new AuthOptions
        {
            Mode = mode,
            Authority = Text("Authority"),
            ClientId = clientId,
            Audiences = audiences.Count > 0 ? audiences : [clientId],
            Scopes = List(section, "Scopes") is { Count: > 0 } scopes ? scopes : ["openid", "profile", "email", "offline_access"],
            RequiredGroups = Text("RequiredGroup").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            GroupsClaim = Text("GroupsClaim", "groups"),
        };
        if (mode == AuthMode.Oidc && (!Uri.TryCreate(options.Authority, UriKind.Absolute, out _) || options.ClientId == ""))
        {
            throw new InvalidOperationException("Auth:Mode is Oidc, so Auth:Authority (the issuer's full URL) and Auth:ClientId have to be set.");
        }
        return options;
    }

    /// <summary>Reads <c>Auth__Scopes="openid profile"</c> as well as <c>Auth__Scopes__0=openid</c>.</summary>
    private static List<string> List(IConfigurationSection section, string key)
    {
        var child = section.GetSection(key);
        return child.Value is { } line
            ? [.. line.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            : [.. child.GetChildren().Select(item => item.Value?.Trim()).OfType<string>().Where(value => value != "")];
    }
}
