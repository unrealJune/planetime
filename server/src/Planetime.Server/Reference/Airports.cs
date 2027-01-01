using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Serialization;
using Planetime.Server.Geo;

namespace Planetime.Server.Reference;

/// <summary>An airport as the API returns it. See docs/API.md.</summary>
public sealed record Airport(string Icao, string? Iata, string Name, string? City, string? Country, double Lat, double Lon, int? Elevation)
{
    public string ShortName { get; } = AirportNames.Shorten(Name);

    /// <summary>Importance on the map, 0 first.</summary>
    [JsonIgnore] public int Rank { get; init; }

    /// <summary>The name and city in plain letters, when they have any others.</summary>
    [JsonIgnore] public string Folded { get; init; } = "";
}

public sealed record Runway(string Airport, string Name, int? WidthFt, int? LengthFt, double Lat1, double Lon1, double Lat2, double Lon2);

/// <summary>Airports with scheduled service and every medium or large one, from OurAirports.</summary>
public sealed class Airports
{
    private readonly FrozenDictionary<string, Airport> _byIcao;
    private readonly FrozenDictionary<string, Airport> _byIata;

    public Airports()
    {
        All = [.. Table.Read("airports.tsv.gz").Select(cells => new Airport(
            cells[0], Text(cells[1]), cells[2], Text(cells[3]), Text(cells[4]), Number(cells[5]), Number(cells[6]), Whole(cells[7]))
        { Rank = int.Parse(cells[8], CultureInfo.InvariantCulture), Folded = cells[9] })];
        Runways = [.. Table.Read("runways.tsv.gz").Select(cells => new Runway(
            cells[0], cells[1], Whole(cells[2]), Whole(cells[3]), Number(cells[4]), Number(cells[5]), Number(cells[6]), Number(cells[7])))];
        _byIcao = All.DistinctBy(airport => airport.Icao).ToFrozenDictionary(airport => airport.Icao);
        // The list is in order of importance, so the first to claim a code is the one people mean.
        _byIata = All.Where(airport => airport.Iata is not null).DistinctBy(airport => airport.Iata).ToFrozenDictionary(airport => airport.Iata!);
    }

    public IReadOnlyList<Airport> All { get; }
    public IReadOnlyList<Runway> Runways { get; }

    public Airport? Find(string? code) => code is null ? null : _byIcao.GetValueOrDefault(code) ?? _byIata.GetValueOrDefault(code);

    /// <summary>Exact codes first, then names and cities that start with the text, then those that contain it.</summary>
    public IEnumerable<Airport> Search(string text, int limit)
    {
        int? Score(Airport airport)
        {
            if (Is(airport.Iata) || Is(airport.Icao)) return 0;
            if (text.Length < 3) return null;
            if (Starts(airport.City) || Starts(airport.Name) || Starts(airport.Folded)) return 1;
            return HasWord(airport.Name) || HasWord(airport.City) || HasWord(airport.Folded) ? 2 : null;
        }

        bool Is(string? code) => string.Equals(code, text, StringComparison.OrdinalIgnoreCase);
        bool Starts(string? value) => value?.StartsWith(text, StringComparison.OrdinalIgnoreCase) == true;
        bool HasWord(string? value) => value?.Contains(" " + text, StringComparison.OrdinalIgnoreCase) == true;

        return All.Select(airport => (airport, score: Score(airport)))
            .Where(found => found.score is not null)
            .OrderBy(found => found.score).ThenBy(found => found.airport.Rank).ThenBy(found => found.airport.Name.Length)
            .Take(limit)
            .Select(found => found.airport);
    }

    /// <summary>The nearest airport within a distance.</summary>
    public Airport? Near(double lat, double lon, double withinNm) => All
        .Where(airport => Math.Abs(airport.Lat - lat) * 60 <= withinNm)
        .Select(airport => (airport, distance: Sphere.Distance(lat, lon, airport.Lat, airport.Lon)))
        .Where(found => found.distance <= withinNm)
        .MinBy(found => found.distance).airport;

    private static string? Text(string cell) => cell == "" ? null : cell;
    private static double Number(string cell) => double.Parse(cell, CultureInfo.InvariantCulture);
    private static int? Whole(string cell) => double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? (int)Math.Round(number) : null;
}

public static class AirportNames
{
    private static readonly (string Long, string Short)[] Words =
    [
        ("International Airport", "Intl"), ("Intercontinental Airport", "Intercontinental"), ("Air Force Base", "AFB"), ("Air Reserve Base", "ARB"),
        ("Naval Air Station", "NAS"), ("Air National Guard Base", "ANGB"), ("Air Base", "AB"), ("International", "Intl"),
    ];

    /// <summary>"Orlando International Airport" → "Orlando Intl": what fits on one line of a phone.</summary>
    public static string Shorten(string name)
    {
        var text = name;
        if (text.IndexOf('(') is > 0 and var bracket) text = text[..bracket];
        foreach (var (full, brief) in Words) text = text.Replace(full, brief, StringComparison.Ordinal);
        text = text.Replace(" Airport", "", StringComparison.Ordinal);
        text = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd(',', '-', '/', ' ');
        return text == "" ? name : text;
    }
}
