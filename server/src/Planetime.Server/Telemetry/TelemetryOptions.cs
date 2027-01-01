namespace Planetime.Server.Telemetry;

/// <summary>OpenTelemetry's own variables, as far as this server reads them itself. See docs/TELEMETRY.md.</summary>
public sealed record TelemetryOptions
{
    /// <summary>The collector's base address, or null when there is none and everything here is off. Private: it is never told to anyone.</summary>
    public Uri? Collector { get; init; }

    /// <summary>Sent with everything that goes to the collector. Secret.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    public bool Enabled => Collector is not null;

    public static TelemetryOptions Load(IConfiguration config)
    {
        if (config["OTEL_EXPORTER_OTLP_ENDPOINT"]?.Trim() is not { Length: > 0 } address || config["OTEL_SDK_DISABLED"]?.Trim().ToLowerInvariant() == "true") return new TelemetryOptions();
        return new TelemetryOptions
        {
            // Said without repeating the value, which would put the address into the log of a server that fails to start.
            Collector = Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? url : throw new InvalidOperationException("OTEL_EXPORTER_OTLP_ENDPOINT is not a full http(s) URL."),
            Headers = [.. Pairs(config["OTEL_EXPORTER_OTLP_HEADERS"])],
        };
    }

    /// <summary><c>name=value,name=value</c>, with the values percent-encoded.</summary>
    private static IEnumerable<KeyValuePair<string, string>> Pairs(string? text) => (text ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(pair => pair.Split('=', 2, StringSplitOptions.TrimEntries))
        .Where(pair => pair is [{ Length: > 0 }, _])
        .Select(pair => KeyValuePair.Create(pair[0], Uri.UnescapeDataString(pair[1])));
}
