using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Planetime.Server.Reference;
using Planetime.Server.Telemetry;

namespace Planetime.Server.Flights;

/// <summary>The <c>Routes</c> section.</summary>
public sealed record RoutesOptions
{
    /// <summary>
    /// With <c>{folder}</c>, <c>{airline}</c> and <c>{part}</c>, which is <c>all</c>, or the first digit of the number where
    /// an airline has too many routes for one file. Empty turns free routes off.
    /// </summary>
    public string UrlTemplate { get; init; } = "https://raw.githubusercontent.com/vradarserver/standing-data/main/routes/schema-01/{folder}/{airline}-{part}.csv";
}

/// <summary>
/// Callsign → the airports it calls at, in order. From Virtual Radar Server's standing data: a file for each airline,
/// renewed once a day. GitHub learns which airline somebody looks at, and not which flight.
/// </summary>
public sealed partial class Routes(RoutesOptions options, IHttpClientFactory clients, Airports airports, TimeProvider clock, ILogger<Routes> logger)
{
    public const string ClientName = "routes";
    private static readonly TimeSpan Keep = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryAfterFault = TimeSpan.FromMinutes(5);
    private static readonly byte[] Heading = "Callsign,Code,Number,AirlineCode,AirportCodes"u8.ToArray();
    private const int MaxFiles = 500;

    private readonly ConcurrentDictionary<(string Airline, string Part), Cached> _files = new();

    public async Task<IReadOnlyList<Airport>?> FindAsync(string callsign, CancellationToken cancel)
    {
        if (options.UrlTemplate == "" || Callsign().Match(callsign) is not { Success: true } match) return null;
        var (airline, number) = (match.Groups["airline"].Value, match.Groups["number"].Value.TrimStart('0'));
        // As the files write it: DAL0012 is DAL12, and DAL00AB is DAL0AB.
        if (number is "" or [not (>= '0' and <= '9'), ..]) number = "0" + number;

        var file = await FileAsync(airline, "all", cancel) ?? await FileAsync(airline, number[..1], cancel);
        if (file is null || Find(file, airline + number) is not { } codes) return null;
        var stops = codes.Split('-').Select(airports.Find).OfType<Airport>().ToList();
        return stops.Count >= 2 && stops.Count == codes.Count(letter => letter == '-') + 1 ? stops : null;
    }

    /// <summary>The file as it came, which is the smallest way to keep it, or null when there is none.</summary>
    private async Task<byte[]?> FileAsync(string airline, string part, CancellationToken cancel)
    {
        var now = clock.GetUtcNow();
        if (_files.TryGetValue((airline, part), out var old) && old.Until <= now) _files.TryRemove((airline, part), out _);
        if (_files.Count > MaxFiles) _files.Clear();
        Measures.Cache("routes", hit: _files.ContainsKey((airline, part)));
        var cached = _files.GetOrAdd((airline, part), key => new Cached(now + Keep, new Lazy<Task<byte[]?>>(() => FetchAsync(key.Airline, key.Part))));
        return await cached.Routes.Value.WaitAsync(cancel);
    }

    private async Task<byte[]?> FetchAsync(string airline, string part)
    {
        try
        {
            var url = options.UrlTemplate.Replace("{folder}", airline[..1]).Replace("{airline}", airline).Replace("{part}", part);
            using var response = await clients.CreateClient(ClientName).GetAsync(url, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            var file = Array.FindAll(await response.Content.ReadAsByteArrayAsync(CancellationToken.None), letter => letter is not (byte)'"' and not (byte)'\r');
            return file.AsSpan().TrimStart("\uFEFF"u8).StartsWith(Heading) ? file : throw new InvalidDataException("These are not routes.");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            logger.LogWarning("Routes could not be read: {Reason}", error.GetType().Name);
            if (_files.TryGetValue((airline, part), out var cached)) _files[(airline, part)] = cached with { Until = clock.GetUtcNow() + RetryAfterFault };
            return [];
        }
    }

    /// <summary>The airport codes of a callsign, from the fifth column. More may follow one day, but the first five stay where they are.</summary>
    private static string? Find(ReadOnlySpan<byte> file, string callsign)
    {
        var at = file.IndexOf(Encoding.ASCII.GetBytes($"\n{callsign},"));
        if (at < 0) return null;
        var line = file[(at + 1)..];
        if (line.IndexOf((byte)'\n') is var end and >= 0) line = line[..end];
        return Encoding.ASCII.GetString(line).Split(',') is [_, _, _, _, var codes, ..] ? codes : null;
    }

    [GeneratedRegex("^(?<airline>[A-Z]{3})(?<number>[0-9][A-Z0-9]{0,4})$")]
    private static partial Regex Callsign();

    private sealed record Cached(DateTimeOffset Until, Lazy<Task<byte[]?>> Routes);
}
