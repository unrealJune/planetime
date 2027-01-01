using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Planetime.Server.Telemetry;

/// <summary>
/// Passes the apps' own telemetry on to the collector, so that no app has to know where that is. See docs/API.md.
/// Whatever goes wrong behind this server is one answer to them, 503, with nothing in it about the collector.
/// </summary>
public sealed class TelemetryRelay(TelemetryOptions options, IHttpClientFactory clients, ILogger<TelemetryRelay> logger)
{
    public const string ClientName = "telemetry";
    public const int MaxBytes = 1024 * 1024;

    public bool Enabled => options.Enabled;

    /// <param name="signal"><c>traces</c> or <c>logs</c>.</param>
    /// <param name="request">The app's request.</param>
    /// <returns>The status to answer with.</returns>
    public async Task<int> PassOnAsync(string signal, HttpRequest request)
    {
        if (options.Collector is not { } collector) return StatusCodes.Status404NotFound;
        if (!IsPlainJson(request)) return StatusCodes.Status415UnsupportedMediaType;
        if (await ReadAsync(request) is not { } body) return StatusCodes.Status413PayloadTooLarge;
        if (!IsOtlp(body, signal == "traces" ? "resourceSpans" : "resourceLogs")) return StatusCodes.Status400BadRequest;

        var status = await SendAsync(new Uri($"{collector.AbsoluteUri.TrimEnd('/')}/v1/{signal}"), body, signal, request.HttpContext.RequestAborted);
        Measures.Relay(signal, status switch { 202 => "ok", 503 => "failed", _ => "refused" });
        return status;
    }

    private async Task<int> SendAsync(Uri address, ReadOnlyMemory<byte> body, string signal, CancellationToken cancel)
    {
        string reason;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ReadOnlyMemoryContent(body) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            foreach (var (name, value) in options.Headers) message.Headers.TryAddWithoutValidation(name, value);
            using var response = await clients.CreateClient(ClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (response.IsSuccessStatusCode) return StatusCodes.Status202Accepted;
            // These two are about what was sent. Sending it again would end the same way.
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge) return (int)response.StatusCode;
            reason = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            reason = error.GetType().Name;
        }
        logger.LogWarning("The apps' {Signal} could not be passed on: {Reason}", signal, reason);
        return StatusCodes.Status503ServiceUnavailable;
    }

    private static bool IsPlainJson(HttpRequest request) =>
        MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
        && string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
        && request.Headers.ContentEncoding.Count == 0;

    /// <summary>The body, or null when it is too big. A length that is not announced, or not true, is found out while reading.</summary>
    private static async Task<ReadOnlyMemory<byte>?> ReadAsync(HttpRequest request)
    {
        if (request.ContentLength > MaxBytes) return null;
        using var body = new MemoryStream((int)(request.ContentLength ?? 0));
        var buffer = new byte[16 * 1024];
        try
        {
            while (await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted) is > 0 and var read)
            {
                if (body.Length + read > MaxBytes) return null;
                body.Write(buffer, 0, read);
            }
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }
        return body.GetBuffer().AsMemory(0, (int)body.Length);
    }

    private static bool IsOtlp(ReadOnlyMemory<byte> body, string list)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
