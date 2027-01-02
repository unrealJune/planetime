using Planetime.Server.Reference;

namespace Planetime.Server.Feeds;

/// <summary>Chooses the map silhouette.</summary>
public static class Shapes
{
    /// <summary>The type knows best; the emitter category an aircraft broadcasts only says how heavy it is.</summary>
    public static string Of(string? category, AircraftType? type)
    {
        if (category is ['C', ..] or "B6") return category == "B6" ? "drone" : "vehicle";
        if (type is not null) return type.Shape;
        return category switch
        {
            "A1" or "B4" => "light",
            "A2" => "regional",
            "A3" or "A4" or "A6" => "jet",
            "A5" => "heavy",
            "A7" => "helicopter",
            "B1" => "glider",
            "B2" => "balloon",
            _ => "unknown",
        };
    }

    /// <summary>A finer one for some types. Null where the shape is all there is, and for a vehicle that gives an aircraft's type.</summary>
    public static string? OutlineOf(string shape, AircraftType? type) => type?.Shape == shape ? type.Outline : null;
}
