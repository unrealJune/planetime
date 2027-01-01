using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Planetime.Server.Files;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Photos;

/// <summary>The <c>Photos</c> section.</summary>
public sealed record PhotosOptions
{
    public bool Enabled { get; init; } = true;
    public string ApiUrl { get; init; } = "https://commons.wikimedia.org/w/api.php";

    /// <summary>The only hosts images are fetched from: this domain and those below it.</summary>
    public string ImageDomain { get; init; } = "wikimedia.org";
    public int CacheMegabytes { get; init; } = 500;
}

/// <summary>
/// Chooses a photo for each registration and serves it from disk. Images are addressed by an id this server has
/// handed out itself, so the route that serves them cannot be made to fetch anything else.
/// </summary>
public sealed partial class AircraftPhotos
{
    private const int MaxBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan RetryAfterFault = TimeSpan.FromMinutes(1);

    private readonly PhotosOptions _options;
    private readonly Commons _commons;
    private readonly IHttpClientFactory _clients;
    private readonly TimeProvider _clock;
    private readonly ILogger<AircraftPhotos> _logger;
    private readonly string _choices;
    private readonly DiskCache _images;

    private readonly ConcurrentDictionary<string, Choice> _byRegistration = new();
    private readonly ConcurrentDictionary<long, Photo> _byId = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _faults = new();
    private readonly SemaphoreSlim _turn = new(2);

    public AircraftPhotos(PhotosOptions options, Commons commons, ServerOptions server, IHttpClientFactory clients, TimeProvider clock, ILogger<AircraftPhotos> logger)
    {
        (_options, _commons, _clients, _clock, _logger) = (options, commons, clients, clock, logger);
        _choices = Path.Combine(server.DataDir, "photos", "chosen");
        _images = new DiskCache(Path.Combine(server.DataDir, "photos", "images"), options.CacheMegabytes * 1024L * 1024, clock);
        Load();
    }

    public bool Enabled => _options.Enabled;

    /// <summary>The photo of a registration, or null when Commons has none that fits.</summary>
    /// <exception cref="CommonsUnavailableException">Commons could not say.</exception>
    public async Task<Photo?> FindAsync(string registration, CancellationToken cancel)
    {
        if (!Enabled || !Registration().IsMatch(registration)) return null;
        var known = Chosen(registration);
        Measures.Cache("photos", hit: known is not null);
        if (known is not null) return known.Photo;

        await _turn.WaitAsync(cancel);
        try
        {
            if (Chosen(registration) is { } justChosen) return justChosen.Photo;
            if (_faults.TryGetValue(registration, out var failed) && _clock.GetUtcNow() - failed < RetryAfterFault) throw new CommonsUnavailableException("Commons was busy a moment ago.");
            var photo = await _commons.FindAsync(registration, cancel);
            _faults.TryRemove(registration, out _);
            Remember(new Choice(registration, _clock.GetUtcNow(), photo));
            return photo;
        }
        catch (CommonsUnavailableException reason)
        {
            _faults[registration] = _clock.GetUtcNow();
            _logger.LogWarning("A photo could not be looked up: {Reason}", reason.Message);
            throw;
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>The path of a photo's JPEG. Null for an id this server never handed out.</summary>
    public async Task<string?> OpenAsync(long id, CancellationToken cancel)
    {
        if (!_byId.TryGetValue(id, out var photo)) return null;
        var name = $"{id}.jpg";
        if (_images.Find(name, Keep) is { } cached) return cached;

        await _turn.WaitAsync(cancel);
        try
        {
            if (_images.Find(name, Keep) is { } justSaved) return justSaved;
            if (!Uri.TryCreate(photo.FileUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || !IsAllowed(url.Host)) return null;
            using var response = await _clients.CreateClient(Commons.ClientName).GetAsync(url, cancel);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "image/jpeg") throw new CommonsUnavailableException($"The image came back as {(int)response.StatusCode}.");
            var image = await response.Content.ReadAsByteArrayAsync(cancel);
            return image.Length is > 3 and <= MaxBytes && image is [0xFF, 0xD8, 0xFF, ..] ? _images.Save(name, image) : null;
        }
        catch (Exception error) when (error is HttpRequestException || (error is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            throw new CommonsUnavailableException($"The image could not be fetched: {error.GetType().Name}.");
        }
        finally
        {
            _turn.Release();
        }
    }

    private bool IsAllowed(string host) => host == _options.ImageDomain || host.EndsWith("." + _options.ImageDomain, StringComparison.OrdinalIgnoreCase);

    private Choice? Chosen(string registration) =>
        _byRegistration.TryGetValue(registration, out var choice) && _clock.GetUtcNow() - choice.At < Keep ? choice : null;

    private void Remember(Choice choice)
    {
        _byRegistration[choice.Registration] = choice;
        if (choice.Photo is { } photo) _byId[photo.Id] = photo;
        try
        {
            Directory.CreateDirectory(_choices);
            File.WriteAllBytes(Path.Combine(_choices, $"{choice.Registration}.json"), JsonSerializer.SerializeToUtf8Bytes(choice));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The choice of photo could not be saved: {Reason}", error.GetType().Name);
        }
    }

    private void Load()
    {
        if (!Directory.Exists(_choices)) return;
        foreach (var file in Directory.EnumerateFiles(_choices, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<Choice>(File.ReadAllBytes(file)) is not { } choice || _clock.GetUtcNow() - choice.At >= Keep)
                {
                    File.Delete(file);
                    continue;
                }
                _byRegistration[choice.Registration] = choice;
                if (choice.Photo is { } photo) _byId[photo.Id] = photo;
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Skipped an unreadable photo record: {Reason}", error.GetType().Name);
            }
        }
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{1,9}$")]
    private static partial Regex Registration();

    private sealed record Choice(string Registration, DateTimeOffset At, Photo? Photo);
}
