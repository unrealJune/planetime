namespace Planetime.Server.Map;

/// <summary>The <c>Map</c> section: where the base map's tiles come from.</summary>
public sealed record MapOptions
{
    /// <summary>A tile URL in the OpenMapTiles schema, with <c>{z}/{x}/{y}</c>.</summary>
    public string TilesUrl { get; init; } = "https://tiles.openfreemap.org/planet/latest/{z}/{x}/{y}.pbf";
    public int MaxZoom { get; init; } = 14;
    public string Attribution { get; init; } = "<a href=\"https://openfreemap.org\">OpenFreeMap</a> <a href=\"https://www.openmaptiles.org/\">© OpenMapTiles</a> Data from <a href=\"https://www.openstreetmap.org/copyright\">OpenStreetMap</a>";
}
