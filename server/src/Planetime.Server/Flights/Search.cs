using System.Text.RegularExpressions;
using Planetime.Server.Feeds;
using Planetime.Server.Reference;

namespace Planetime.Server.Flights;

// The answer of GET /api/v1/search. See docs/API.md.
public sealed record SearchAnswer(IReadOnlyList<AircraftHit> Aircraft, IReadOnlyList<Airport> Airports);

public sealed record AircraftHit(Aircraft Aircraft, string Title, string? Subtitle);

/// <summary>Finds aircraft and airports by anything printed on a ticket or painted on a tail.</summary>
public sealed partial class Search(AircraftStore store, LiveFeed feed, Airlines airlines, Airports airports, AircraftTypes types, TimeProvider clock)
{
    private const int MaxAircraft = 12;
    private const int MaxAirports = 8;
    private static readonly TimeSpan Visible = TimeSpan.FromMinutes(10);
    // Someone typing "DL2824" passes DL2, DL28 and DL282 on the way. Each would cost a request, so wait for the next
    // key: the app drops the request of an unfinished word, and this one is then never sent.
    private static readonly TimeSpan StillTyping = TimeSpan.FromMilliseconds(400);

    public async Task<SearchAnswer> FindAsync(string typed, CancellationToken cancel)
    {
        var text = typed.Trim();
        var wanted = new Wanted(text, FlightNumbers.Callsigns(text, airlines));
        var hits = Known(wanted);

        if (!hits.Exists(wanted.IsExactly) && wanted.Upstream.Any())
        {
            await Task.Delay(StillTyping, cancel);
            foreach (var (kind, value) in wanted.Upstream)
            {
                if (await feed.LookUpAsync(kind, value, cancel)) hits = Known(wanted);
                if (hits.Exists(wanted.IsExactly)) break;
            }
        }

        return new SearchAnswer([.. hits.Take(MaxAircraft).Select(Describe)], [.. airports.Search(text, MaxAirports)]);
    }

    private List<Aircraft> Known(Wanted wanted)
    {
        var since = clock.GetUtcNow().ToUnixTimeMilliseconds() - (long)Visible.TotalMilliseconds;
        return [.. store.Where(wanted.IsLike, since)
            .OrderByDescending(wanted.IsExactly)
            .ThenBy(aircraft => (aircraft.Callsign ?? aircraft.Registration)?.Length)
            .ThenBy(aircraft => aircraft.Callsign ?? aircraft.Registration, StringComparer.Ordinal)];
    }

    private AircraftHit Describe(Aircraft aircraft)
    {
        var type = types.Find(aircraft.TypeCode);
        if (FlightNumbers.Read(aircraft.Callsign, airlines) is var (airline, number))
        {
            // Everyone knows a 737-800. A 45 needs its Learjet.
            return new AircraftHit(aircraft, number, Join(airline.Name, (type?.Kind == "Airliner" ? type.Model : type?.Name) ?? aircraft.TypeCode));
        }
        var title = aircraft.Callsign ?? aircraft.Registration ?? aircraft.Hex.ToUpperInvariant();
        return new AircraftHit(aircraft, title, Join(type?.Name ?? aircraft.TypeCode, aircraft.Registration == title ? null : aircraft.Registration));
    }

    private static string? Join(params string?[] parts) => parts.Where(part => !string.IsNullOrEmpty(part)).ToList() is { Count: > 0 } there ? string.Join(" · ", there) : null;

    /// <summary>What somebody typed, compared with one aircraft at a time.</summary>
    private sealed class Wanted(string text, IReadOnlyList<string> callsigns)
    {
        private readonly string _plain = text.Replace("-", "").Replace(" ", "").ToUpperInvariant();

        public bool IsExactly(Aircraft aircraft) =>
            (aircraft.Callsign is { } callsign && (callsigns.Contains(callsign) || callsign == _plain))
            || Plain(aircraft.Registration) == _plain
            || aircraft.Hex.Equals(_plain, StringComparison.OrdinalIgnoreCase);

        public bool IsLike(Aircraft aircraft) =>
            IsExactly(aircraft)
            || Starts(aircraft.Callsign, _plain)
            || Starts(Plain(aircraft.Registration), _plain)
            || callsigns.Any(callsign => Starts(aircraft.Callsign, callsign))
            || (_plain.Length >= 4 && Starts(aircraft.Hex.ToUpperInvariant(), _plain));

        /// <summary>
        /// The lookups worth a request, when the text is a complete callsign, registration or address. 7C788F is an
        /// address and reads like a flight number, so there can be a second.
        /// </summary>
        public IEnumerable<(LookupKind Kind, string Value)> Upstream
        {
            get
            {
                if (UsRegistration().IsMatch(_plain)) yield return (LookupKind.Registration, _plain);
                else if (callsigns is [var callsign, ..]) yield return (LookupKind.Callsign, callsign);
                else if (DashedRegistration().IsMatch(text)) yield return (LookupKind.Registration, text.ToUpperInvariant());

                if (Address().IsMatch(_plain) && _plain.Any(char.IsAsciiDigit)) yield return (LookupKind.Hex, _plain.ToLowerInvariant());
            }
        }

        private static string? Plain(string? registration) => registration?.Replace("-", "");
        private static bool Starts(string? value, string start) => start.Length > 0 && value?.StartsWith(start, StringComparison.Ordinal) == true;
    }

    [GeneratedRegex("^N[1-9][0-9]{0,4}$|^N[1-9][0-9]{0,3}[A-HJ-NP-Z]$|^N[1-9][0-9]{0,2}[A-HJ-NP-Z]{2}$")]
    private static partial Regex UsRegistration();

    [GeneratedRegex("^[0-9A-F]{6}$")]
    private static partial Regex Address();

    [GeneratedRegex("^[A-Za-z0-9]{1,2}-[A-Za-z0-9]{3,5}$")]
    private static partial Regex DashedRegistration();
}
