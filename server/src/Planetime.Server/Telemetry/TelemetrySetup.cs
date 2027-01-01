using System.Diagnostics;
using Microsoft.Extensions.Http;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Planetime.Server.Swim;

namespace Planetime.Server.Telemetry;

public static class TelemetrySetup
{
    /// <summary>Sends traces, metrics and logs to the collector in <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>. Without one, nothing is set up at all.</summary>
    public static void AddPlanetimeTelemetry(this WebApplicationBuilder builder, TelemetryOptions telemetry)
    {
        builder.Services.AddSingleton(telemetry);
        builder.Services.AddSingleton<TelemetryRelay>();
        if (!telemetry.Enabled) return;

        // Our defaults go where the standard variables are read, so the exporter sees one or the other.
        var config = builder.Configuration;
        if (string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_PROTOCOL"])) config["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf";
        if (string.IsNullOrWhiteSpace(config["OTEL_SERVICE_NAME"]) && config["OTEL_RESOURCE_ATTRIBUTES"]?.Contains("service.name=", StringComparison.Ordinal) != true)
        {
            config["OTEL_SERVICE_NAME"] = "planetime-server";
        }

        // The usual propagator would put the trace, and any baggage an app sent along, into requests to other people's services.
        Sdk.SetDefaultTextMapPropagator(new TraceContextPropagator());

        builder.Services.AddHostedService<Gauges>();
        builder.Services.AddHostedService<SwimWatch>();
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddAttributes([new("service.version", ServerOptions.Version)]))
            .WithTracing(traces => traces
                .AddSource(Measures.Name)
                .AddAspNetCoreInstrumentation(web => web.Filter = http => IsApi(http.Request.Path))
                .AddHttpClientInstrumentation(http =>
                {
                    http.FilterHttpRequestMessage = request => SourceHandler.NameOf(request) != TelemetryRelay.ClientName;
                    http.EnrichWithHttpRequestMessage = (span, request) =>
                    {
                        var name = SourceHandler.NameOf(request) ?? "other";
                        span.DisplayName = $"{request.Method} {name}";
                        span.SetTag("planetime.client", name);
                    };
                })
                .AddProcessor(new Privacy.Spans()))
            .WithMetrics(metrics => metrics
                .AddMeter(Measures.Name)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddView(Privacy.View)
                // An exemplar carries the tags that the view has just taken off.
                .SetExemplarFilter(ExemplarFilterType.AlwaysOff))
            .WithLogging(logs => logs.AddProcessor(new Privacy.Logs()), options =>
            {
                options.IncludeFormattedMessage = true;
                options.IncludeScopes = false;
            })
            .UseOtlpExporter();
    }

    /// <summary>Files, health checks and the relay would only be noise.</summary>
    private static bool IsApi(PathString path) => path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/v1/telemetry");
}

/// <summary>Writes the name of the client on each request it makes, so that telemetry can say who was asked without the address.</summary>
public sealed class SourceHandler(string name) : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<string> Key = new("planetime.client");

    public static string? NameOf(HttpRequestMessage request) => request.Options.TryGetValue(Key, out var name) ? name : null;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        request.Options.Set(Key, name);
        System.Net.Http.Metrics.HttpMetricsEnrichmentContext.AddCallback(request, context => context.AddCustomTag("planetime.client", NameOf(context.Request)));
        return base.SendAsync(request, cancel);
    }
}
