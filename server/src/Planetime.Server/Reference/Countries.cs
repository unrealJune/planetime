using System.Globalization;

namespace Planetime.Server.Reference;

/// <summary>Where an aircraft is registered, from the block its 24-bit address falls in (ICAO Annex 10, volume III).</summary>
public sealed class Countries
{
    private readonly (int First, int Last, string Name)[] _blocks =
        [.. Table.Read("countries.tsv").Select(cells => (Hex(cells[0]), Hex(cells[1]), cells[2]))];

    public string? Of(string hex)
    {
        // A leading "~" marks an address that ICAO did not assign.
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var address)) return null;
        var (low, high) = (0, _blocks.Length - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var block = _blocks[middle];
            if (address < block.First) high = middle - 1;
            else if (address > block.Last) low = middle + 1;
            else return block.Name;
        }
        return null;
    }

    private static int Hex(string text) => int.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
