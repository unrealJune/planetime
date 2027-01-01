using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;

namespace Planetime.Server.Auth;

public static class AuthSetup
{
    /// <summary>
    /// Makes this server an OAuth 2.0 resource server: it checks the access tokens an identity provider issued and
    /// issues none itself. The fallback policy guards every route that does not say otherwise, so a new one
    /// starts out closed.
    /// </summary>
    public static IServiceCollection AddPlanetimeAuth(this IServiceCollection services, AuthOptions auth, IHostEnvironment environment)
    {
        services.AddSingleton(auth);
        // Authentication brings this along for cookies. There are none here, so its keys stay in memory instead of on a disk that is read-only.
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        if (auth.Mode == AuthMode.None)
        {
            services.AddAuthentication();
            services.AddAuthorization();
            return services;
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(jwt =>
        {
            jwt.Authority = auth.Authority;
            jwt.RequireHttpsMetadata = !environment.IsDevelopment();
            jwt.MapInboundClaims = false;
            jwt.TokenValidationParameters.ValidAudiences = auth.Audiences;
            jwt.TokenValidationParameters.NameClaimType = "preferred_username";
            jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
            jwt.Events = new JwtBearerEvents { OnChallenge = ChallengeAsync };
        });

        var policy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser();
        if (auth.RequiredGroups.Count > 0) policy.RequireClaim(auth.GroupsClaim, auth.RequiredGroups);
        var guard = policy.Build();
        services.AddAuthorizationBuilder().SetDefaultPolicy(guard).SetFallbackPolicy(guard);
        return services;
    }

    /// <summary>A 401 says where to learn how to sign in (RFC 9728, section 5.1).</summary>
    private static async Task ChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        var http = context.HttpContext;
        var metadata = $"resource_metadata=\"{http.RequestServices.GetRequiredService<ServerOptions>().BaseUrl(http.Request)}/.well-known/oauth-protected-resource\"";
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        http.Response.Headers.WWWAuthenticate = context.AuthenticateFailure is null ? $"Bearer {metadata}" : $"Bearer error=\"invalid_token\", {metadata}";
        await Results.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: context.AuthenticateFailure is null ? "Sign in first." : "The access token is not valid, or has expired.").ExecuteAsync(http);
    }
}
