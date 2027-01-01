using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Planetime.Server.Files;
using Planetime.Server.Reference;

namespace Planetime.Server.Logos;

/// <summary>The <c>Logos</c> section.</summary>
public sealed record LogosOptions
{
    /// <summary>With <c>{iata}</c> and/or <c>{icao}</c>. Empty turns logos off; the app then draws initials.</summary>
    public string UrlTemplate { get; init; } = "https://images.kiwi.com/airlines/128/{iata}.png";

    public bool Enabled => UrlTemplate != "";
}

/// <summary>Airline logos, fetched once and kept on disk.</summary>
public sealed partial class AirlineLogos(LogosOptions options, ServerOptions server, Airlines airlines, IHttpClientFactory clients, TimeProvider clock, ILogger<AirlineLogos> logger)
{
    public const string ClientName = "logos";
    private const int MaxBytes = 512 * 1024;
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan KeepMiss = TimeSpan.FromDays(1);
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly DiskCache _cache = new(Path.Combine(server.DataDir, "logos"), 50 * 1024 * 1024, clock);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _misses = new();
    private readonly SemaphoreSlim _turn = new(4);

    public bool Enabled => options.Enabled;

    public string? UrlFor(AirlineEntry airline) => SourceOf(airline) is null ? null : $"/api/v1/airlines/{airline.Icao}/logo";

    /// <summary>The path of the logo's PNG, or null when there is none.</summary>
    public async Task<string?> FindAsync(string icao, CancellationToken cancel)
    {
        if (!Icao().IsMatch(icao) || airlines.Find(icao) is not { } airline || SourceOf(airline) is not { } source) return null;
        var name = $"{icao}.png";
        if (_cache.Find(name, Keep) is { } cached) return cached;
        if (_misses.TryGetValue(icao, out var missed) && clock.GetUtcNow() - missed < KeepMiss) return null;

        await _turn.WaitAsync(cancel);
        try
        {
            if (_cache.Find(name, Keep) is { } justSaved) return justSaved;
            if (await FetchAsync(source, cancel) is { } image) return _cache.Save(name, image);
            _misses[icao] = clock.GetUtcNow();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
        {
            logger.LogWarning("An airline's logo could not be fetched: {Reason}", error.GetType().Name);
        }
        finally
        {
            _turn.Release();
        }
        return null;
    }

    private async Task<byte[]?> FetchAsync(string url, CancellationToken cancel)
    {
        using var response = await clients.CreateClient(ClientName).GetAsync(url, cancel);
        // Anything but a PNG means there is no logo: the default source redirects to a generic picture.
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "image/png") return null;
        var image = await response.Content.ReadAsByteArrayAsync(cancel);
        return image.Length is > 8 and <= MaxBytes && image.AsSpan().StartsWith(PngSignature) ? image : null;
    }

    private string? SourceOf(AirlineEntry airline)
    {
        if (!options.Enabled || (options.UrlTemplate.Contains("{iata}", StringComparison.Ordinal) && !Iata().IsMatch(airline.Iata ?? ""))) return null;
        return options.UrlTemplate.Replace("{iata}", airline.Iata).Replace("{icao}", airline.Icao);
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex Icao();

    [GeneratedRegex("^[A-Z0-9]{2}$")]
    private static partial Regex Iata();
}
