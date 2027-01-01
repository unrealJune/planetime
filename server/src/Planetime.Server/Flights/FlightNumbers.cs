using System.Text.RegularExpressions;
using Planetime.Server.Reference;

namespace Planetime.Server.Flights;

/// <summary>Between what a crew says on the radio (DAL2824) and what a ticket says (DL2824).</summary>
public static partial class FlightNumbers
{
    /// <summary>The airline and flight number behind a callsign, or null when it is not an airline's.</summary>
    public static (AirlineEntry Airline, string Number)? Read(string? callsign, Airlines airlines)
    {
        if (callsign is null || AirlineCallsign().Match(callsign) is not { Success: true } match) return null;
        if (airlines.Find(match.Groups["airline"].Value) is not { } airline) return null;

        // DAL2824 is DL2824, and DAL12P is DL12P. A callsign such as RYR7VK was chosen so that it does not
        // sound like its flight number, so it is shown as it is instead of turned into one that doesn't exist.
        var plain = TicketNumber().Match(match.Groups["flight"].Value);
        return plain.Success && airline.Iata is { } iata ? (airline, $"{iata}{plain.Groups["digits"].Value}{plain.Groups["letter"].Value}") : (airline, callsign);
    }

    /// <summary>
    /// The callsigns that a typed flight could be flying under, most likely first: "DL2824", "dl 2824",
    /// "delta 2824" and "DAL2824" all lead with DAL2824.
    /// </summary>
    public static IReadOnlyList<string> Callsigns(string typed, Airlines airlines)
    {
        if (SplitFlight().Match(typed.Trim()) is not { Success: true } match) return [];
        var (who, flight) = (match.Groups["who"].Value.Trim(), match.Groups["flight"].Value.ToUpperInvariant());
        flight = flight.TrimStart('0') is { Length: > 0 } trimmed ? trimmed : flight;

        IEnumerable<AirlineEntry> candidates = who.Length switch
        {
            2 => airlines.WithIata(who.ToUpperInvariant()),
            3 when airlines.Find(who.ToUpperInvariant()) is { } airline => [airline],
            >= 4 => airlines.Named(who),
            _ => [],
        };
        return [.. candidates.Take(8).Select(airline => airline.Icao + flight)];
    }

    [GeneratedRegex("^(?<airline>[A-Z]{3})(?<flight>[0-9][0-9A-Z]{0,4})$")]
    private static partial Regex AirlineCallsign();

    [GeneratedRegex("^0*(?<digits>[1-9][0-9]{0,3})(?<letter>[A-Z]?)$")]
    private static partial Regex TicketNumber();

    /// <summary>Two characters of an IATA code may include one digit (9E, B6), so a code of two is tried before the number.</summary>
    [GeneratedRegex("^(?<who>[A-Za-z]{3,}(?: [A-Za-z]+)*|[A-Za-z][A-Za-z0-9]|[0-9][A-Za-z])[ -]?(?<flight>[0-9]{1,4}[A-Za-z]{0,2})$")]
    private static partial Regex SplitFlight();
}
