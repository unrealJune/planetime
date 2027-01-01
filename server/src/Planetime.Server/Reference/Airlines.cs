using System.Collections.Frozen;

namespace Planetime.Server.Reference;

public sealed record AirlineEntry(string Icao, string? Iata, string Name);

/// <summary>Airlines by their three-letter code, from Virtual Radar Server's standing data.</summary>
public sealed class Airlines
{
    private readonly FrozenDictionary<string, AirlineEntry> _byIcao;
    private readonly ILookup<string, AirlineEntry> _byIata;
    private readonly IReadOnlyList<AirlineEntry> _all;

    public Airlines()
    {
        _all = [.. Table.Read("airlines.tsv.gz").Select(cells => new AirlineEntry(cells[0], cells[1] == "" ? null : cells[1], cells[2]))];
        _byIcao = _all.DistinctBy(airline => airline.Icao).ToFrozenDictionary(airline => airline.Icao);
        // Codes are shared; the table lists the one people mean first.
        _byIata = _all.Where(airline => airline.Iata is not null).ToLookup(airline => airline.Iata!);
    }

    public AirlineEntry? Find(string icao) => _byIcao.GetValueOrDefault(icao);

    public IEnumerable<AirlineEntry> WithIata(string iata) => _byIata[iata];

    /// <summary>"delta" → Delta Air Lines first, then others whose names start that way.</summary>
    public IEnumerable<AirlineEntry> Named(string text)
    {
        string[] plain = [text, $"{text} Airlines", $"{text} Air Lines", $"{text} Airways", $"{text} Air"];
        return _all.Where(airline => airline.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(airline => plain.Contains(airline.Name, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(airline => airline.Iata is null)
            .ThenBy(airline => airline.Name.Length);
    }
}
