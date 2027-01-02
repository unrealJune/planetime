using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Planetime.Server.Reference;

namespace Planetime.Server.Map;

/// <summary>A document that never changes while the server runs, compressed once.</summary>
public sealed record PackedDocument(byte[] Plain, byte[] Gzip, byte[] Brotli, string Tag)
{
    public static PackedDocument From(byte[] plain) => new(
        plain,
        Pack(plain, stream => new GZipStream(stream, CompressionLevel.Optimal)),
        Pack(plain, stream => new BrotliStream(stream, CompressionLevel.Optimal)),
        Convert.ToHexStringLower(SHA256.HashData(plain).AsSpan(0, 8)));

    private static byte[] Pack(byte[] plain, Func<Stream, Stream> open)
    {
        using var packed = new MemoryStream();
        using (var stream = open(packed)) stream.Write(plain);
        return packed.ToArray();
    }
}

/// <summary>Airports and runways as GeoJSON for the map.</summary>
public sealed class MapData(Airports airports)
{
    // Where names are too close to each other, the map keeps the one that comes first.
    private readonly Lazy<PackedDocument> _airports = new(() => Collection(airports.All.OrderBy(airport => airport.Rank), writer: (json, airport) =>
    {
        json.WriteString("type", "Point");
        json.WritePropertyName("coordinates");
        Point(json, airport.Lon, airport.Lat);
    }, properties: (json, airport) =>
    {
        json.WriteString("icao", airport.Icao);
        json.WriteString("iata", airport.Iata);
        json.WriteString("name", airport.ShortName);
        json.WriteNumber("rank", airport.Rank);
    }));

    private readonly Lazy<PackedDocument> _runways = new(() => Collection(airports.Runways, writer: (json, runway) =>
    {
        json.WriteString("type", "LineString");
        json.WriteStartArray("coordinates");
        Point(json, runway.Lon1, runway.Lat1);
        Point(json, runway.Lon2, runway.Lat2);
        json.WriteEndArray();
    }, properties: (json, runway) =>
    {
        json.WriteString("airport", runway.Airport);
        json.WriteString("name", runway.Name);
        // Most runways without a width on record are small ones.
        json.WriteNumber("widthFt", runway.WidthFt ?? 75);
    }));

    public PackedDocument Airports => _airports.Value;
    public PackedDocument Runways => _runways.Value;

    private static PackedDocument Collection<T>(IEnumerable<T> items, Action<Utf8JsonWriter, T> writer, Action<Utf8JsonWriter, T> properties)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", "FeatureCollection");
            json.WriteStartArray("features");
            foreach (var item in items)
            {
                json.WriteStartObject();
                json.WriteString("type", "Feature");
                json.WriteStartObject("geometry");
                writer(json, item);
                json.WriteEndObject();
                json.WriteStartObject("properties");
                properties(json, item);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return PackedDocument.From(buffer.ToArray());
    }

    private static void Point(Utf8JsonWriter json, double lon, double lat)
    {
        json.WriteStartArray();
        json.WriteNumberValue(lon);
        json.WriteNumberValue(lat);
        json.WriteEndArray();
    }
}
