using System.IO.Compression;

namespace Planetime.Server.Ways;

/// <summary>The corridors on disk: places, directions and how many flew there, and nothing about who. About 7 bytes for each.</summary>
public sealed class CorridorsFile(ServerOptions server, ILogger<CorridorsFile> logger)
{
    private const int Version = 1;
    /// <summary>In parts of a degree, about 50 m.</summary>
    private const double Step = 2000;

    private readonly string _path = Path.Combine(server.DataDir, "corridors.gz");

    public void Save(Corridors corridors)
    {
        // Neighbors one after the other, so that the numbers between them are small.
        var knots = corridors.All.OrderBy(knot => (int)Math.Floor(knot.Lat * 4)).ThenBy(knot => knot.Lon).ToArray();
        try
        {
            Directory.CreateDirectory(server.DataDir);
            var fresh = _path + ".new";
            using (var file = new BinaryWriter(new GZipStream(File.Create(fresh), CompressionLevel.Fastest)))
            {
                var latest = knots.Length == 0 ? 0 : knots.Max(knot => knot.Day);
                file.Write(Version);
                file.Write(latest);
                file.Write7BitEncodedInt(knots.Length);
                var (lat, lon) = (0, 0);
                foreach (var knot in knots)
                {
                    Write(file, knot.Lat, ref lat);
                    Write(file, knot.Lon, ref lon);
                    file.Write((byte)Math.Round(knot.Course / 360 * 256));
                    file.Write7BitEncodedInt((int)Math.Round(knot.Flights * 4));
                    file.Write7BitEncodedInt(latest - knot.Day);
                }
            }
            File.Move(fresh, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The air corridors could not be saved: {Reason}", error.GetType().Name);
        }
    }

    public void Load(Corridors corridors)
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var file = new BinaryReader(new GZipStream(File.OpenRead(_path), CompressionMode.Decompress));
            if (file.ReadInt32() != Version) throw new InvalidDataException();
            var latest = file.ReadInt32();
            var count = file.Read7BitEncodedInt();
            if (count is < 0 or > Corridors.Most * 4) throw new InvalidDataException();
            List<Knot> knots = [];
            var (lat, lon) = (0, 0);
            for (; count > 0; count--)
            {
                var knot = new Knot(Read(file, ref lat, 90), Read(file, ref lon, 180), file.ReadByte() * 360f / 256, file.Read7BitEncodedInt() / 4f, latest - file.Read7BitEncodedInt());
                knots.Add(knot.Flights > 0 ? knot : throw new InvalidDataException());
            }
            // Nothing of a file that breaks off in the middle.
            corridors.Restore(knots);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            logger.LogWarning("The air corridors could not be read, and are learned anew: {Reason}", error.GetType().Name);
        }
    }

    private static void Write(BinaryWriter file, float degrees, ref int last)
    {
        var next = (int)Math.Round(degrees * Step);
        var change = next - last;
        last = next;
        // Small numbers of either sign take few bytes this way.
        file.Write7BitEncodedInt(change << 1 ^ change >> 31);
    }

    private static float Read(BinaryReader file, ref int last, int most)
    {
        var change = file.Read7BitEncodedInt();
        last += (int)((uint)change >> 1) ^ -(change & 1);
        return Math.Abs(last) <= most * Step ? (float)(last / Step) : throw new InvalidDataException();
    }
}
