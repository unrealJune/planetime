using Microsoft.AspNetCore.Mvc;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Endpoints;

/// <summary>Where the signed-in apps leave their own telemetry. Guarded like the rest of /api/v1.</summary>
public static class TelemetryEndpoints
{
    public static void MapTelemetry(this IEndpointRouteBuilder app)
    {
        foreach (var signal in new[] { "traces", "logs" })
        {
            app.MapPost($"/api/v1/telemetry/{signal}", async (HttpRequest request, TelemetryRelay relay) => Results.StatusCode(await relay.PassOnAsync(signal, request)))
                // The only two routes that take a body; everywhere else the limit is zero.
                .WithMetadata(new RequestSizeLimitAttribute(TelemetryRelay.MaxBytes))
                .DisableHttpMetrics();
        }
    }
}
