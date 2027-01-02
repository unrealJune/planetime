using System.Collections.Frozen;

namespace Planetime.Server.Reference;

/// <summary>
/// What an ICAO type designator stands for, and the silhouette it gets on the map. Shape is the kind it belongs to, and Outline
/// its own, if it has one.
/// </summary>
public sealed record AircraftType(string Code, string Manufacturer, string Model, string Kind, string Shape, string? Outline)
{
    public string Name => $"{Manufacturer} {Model}";
}

public sealed class AircraftTypes
{
    private readonly FrozenDictionary<string, AircraftType> _byCode =
        Table.Read("types.tsv").Select(cells => new AircraftType(cells[0], cells[1], cells[2], cells[3], cells[4], cells.ElementAtOrDefault(5)))
            .ToFrozenDictionary(type => type.Code);

    public int Count => _byCode.Count;

    public IEnumerable<AircraftType> All => _byCode.Values;

    public AircraftType? Find(string? code) => code is null ? null : _byCode.GetValueOrDefault(code);
}
