using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Planetime.Server.Files;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Liveries;

/// <summary>The <c>Liveries</c> section.</summary>
public sealed record LiveriesOptions
{
    public bool Enabled { get; init; } = true;

    /// <summary>Each aircraft's page is below this, and its image must be on the same host.</summary>
    public string SiteUrl { get; init; } = "https://everylivery.com/";
    public int CacheMegabytes { get; init; } = 200;
}

/// <summary>
/// Drawings of aircraft in their very own colors, kept on disk. One is asked for when somebody opens the aircraft, one at a
/// time, and the site is left alone for a while when it has trouble. Every way this can fail looks like having no drawing.
/// </summary>
public sealed partial class AircraftLiveries(LiveriesOptions options, ServerOptions server, IHttpClientFactory clients, TimeProvider clock, ILogger<AircraftLiveries> logger)
{
    public const string ClientName = "liveries";
    private const int MaxBytes = 3 * 1024 * 1024;
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan KeepMiss = TimeSpan.FromDays(1);
    private static readonly TimeSpan RestAfterFault = TimeSpan.FromMinutes(5);

    private readonly Uri _site = new(options.SiteUrl);
    private readonly DiskCache _pages = new(Path.Combine(server.DataDir, "liveries", "pages"), 20 * 1024 * 1024, clock);
    private readonly DiskCache _images = new(Path.Combine(server.DataDir, "liveries", "images"), options.CacheMegabytes * 1024L * 1024, clock);
    private readonly SemaphoreSlim _turn = new(1);
    private DateTimeOffset _restUntil;

    public bool Enabled => options.Enabled;

    /// <summary>The drawing of an aircraft, or null when there is none.</summary>
    public async Task<Livery?> FindAsync(string registration, CancellationToken cancel)
    {
        if (!Enabled || !Registration().IsMatch(registration)) return null;
        var id = registration.ToLowerInvariant();
        var known = TryKnown(id, out var livery);
        Measures.Cache("liveries", hit: known);
        if (known) return livery;

        await _turn.WaitAsync(cancel);
        try
        {
            if (TryKnown(id, out livery) || clock.GetUtcNow() < _restUntil) return livery;
            var page = new Uri(_site, id);
            using var response = await clients.CreateClient(ClientName).GetAsync(page, cancel);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NotFound)) throw new HttpRequestException(null, null, response.StatusCode);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                livery = EveryLivery.Read(await response.Content.ReadAsStringAsync(cancel), registration, page, out var understood);
                if (!understood) logger.LogWarning("A page about a livery could not be read. Has the site changed?");
            }
            if (livery is null) _pages.Save($"{id}.none", []);
            else _pages.Save($"{id}.json", JsonSerializer.SerializeToUtf8Bytes(livery));
        }
        catch (Exception error) when (IsFault(error, cancel))
        {
            Rest(error);
        }
        finally
        {
            _turn.Release();
        }
        return livery;
    }

    /// <summary>The path of a drawing's WebP. Null for an aircraft whose drawing this server hasn't found itself.</summary>
    public async Task<string?> OpenAsync(string id, CancellationToken cancel)
    {
        if (!Enabled || !Registration().IsMatch(id.ToUpperInvariant()) || !TryKnown(id.ToLowerInvariant(), out var livery) || livery is null) return null;
        // Their address changes with the drawing, so a new one doesn't hide behind the old.
        var name = $"{livery.Id}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(livery.ImageUrl)))[..12]}.webp";
        if (_images.Find(name, Keep) is { } cached) return cached;

        await _turn.WaitAsync(cancel);
        try
        {
            if (_images.Find(name, Keep) is { } justSaved) return justSaved;
            if (clock.GetUtcNow() < _restUntil || !Uri.TryCreate(livery.ImageUrl, UriKind.Absolute, out var url) || url.Scheme != _site.Scheme || url.Authority != _site.Authority) return null;
            using var response = await clients.CreateClient(ClientName).GetAsync(url, cancel);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
            var image = await response.Content.ReadAsByteArrayAsync(cancel);
            if (response.Content.Headers.ContentType?.MediaType == "image/webp" && image.Length <= MaxBytes && IsWebP(image)) return _images.Save(name, image);
            logger.LogWarning("An image of a livery was not one");
        }
        catch (Exception error) when (IsFault(error, cancel))
        {
            Rest(error);
        }
        finally
        {
            _turn.Release();
        }
        return null;
    }

    /// <summary>Whether it has been looked up before, and what came of it.</summary>
    private bool TryKnown(string id, out Livery? livery)
    {
        livery = null;
        if (_pages.Find($"{id}.none", KeepMiss) is not null) return true;
        if (_pages.Find($"{id}.json", Keep) is not { } path) return false;
        try { livery = JsonSerializer.Deserialize<Livery>(File.ReadAllBytes(path)); }
        catch (Exception error) when (error is JsonException or IOException) { }
        return livery is not null;
    }

    private static bool IsWebP(ReadOnlySpan<byte> image) => image.Length > 12 && image.StartsWith("RIFF"u8) && image[8..].StartsWith("WEBP"u8);

    private static bool IsFault(Exception error, CancellationToken cancel) =>
        error is HttpRequestException or IOException or UnauthorizedAccessException || (error is TaskCanceledException && !cancel.IsCancellationRequested);

    private void Rest(Exception error)
    {
        _restUntil = clock.GetUtcNow() + RestAfterFault;
        logger.LogWarning("A livery could not be fetched: {Reason}", error is HttpRequestException { StatusCode: { } status } ? $"HTTP {(int)status}" : error.GetType().Name);
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{1,9}$")]
    private static partial Regex Registration();
}
