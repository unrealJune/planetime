using System.IO.Compression;
using Planetime.Server.Geo;

namespace Planetime.Server.Ways;

/// <summary>
/// What was learned, on disk: numbers that say what changes from one spot to the next, so that a way takes about 60 bytes. It
/// names airports and airlines' callsigns, and no aircraft.
/// </summary>
public sealed class WaysFile(ServerOptions server, ILogger<WaysFile> logger)
{
    private const int Version = 1;
    /// <summary>In parts of a degree, about 100 m.</summary>
    private const double Step = 1000;
    private const int MostOfOne = 200;

    private readonly string _path = Path.Combine(server.DataDir, "ways.gz");

    public void Save(KnownWays known)
    {
        var (ways, habits) = known.Everything();
        try
        {
            Directory.CreateDirectory(server.DataDir);
            var fresh = _path + ".new";
            using (var file = new BinaryWriter(new GZipStream(File.Create(fresh), CompressionLevel.Fastest)))
            {
                file.Write(Version);
                file.Write7BitEncodedInt(ways.Length);
                foreach (var (pair, all) in ways)
                {
                    file.Write(pair.From);
                    file.Write(pair.To);
                    file.Write7BitEncodedInt(all.Length);
                    foreach (var way in all) Write(file, way);
                }
                file.Write7BitEncodedInt(habits.Length);
                foreach (var (callsign, all) in habits)
                {
                    file.Write(callsign);
                    file.Write7BitEncodedInt(all.Length);
                    foreach (var habit in all)
                    {
                        file.Write(habit.From);
                        file.Write(habit.To);
                        file.Write7BitEncodedInt(habit.Flights);
                        file.Write7BitEncodedInt(habit.Day);
                    }
                }
            }
            File.Move(fresh, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The usual ways could not be saved: {Reason}", error.GetType().Name);
        }
    }

    public void Load(KnownWays known)
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var file = new BinaryReader(new GZipStream(File.OpenRead(_path), CompressionMode.Decompress));
            if (file.ReadInt32() != Version) throw new InvalidDataException();
            var ways = new List<(Pair, KnownWay[])>();
            for (var left = file.Read7BitEncodedInt(); left > 0; left--)
            {
                var pair = new Pair(file.ReadString(), file.ReadString());
                ways.Add((pair, [.. Enumerable.Range(0, Count(file)).Select(_ => ReadWay(file))]));
            }
            var habits = new List<(string, Habit[])>();
            for (var left = file.Read7BitEncodedInt(); left > 0; left--)
            {
                var callsign = file.ReadString();
                habits.Add((callsign, [.. Enumerable.Range(0, Count(file)).Select(_ => new Habit(file.ReadString(), file.ReadString(), file.Read7BitEncodedInt(), file.Read7BitEncodedInt()))]));
            }
            // Nothing of a file that breaks off in the middle.
            known.Restore(ways, habits);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning("The usual ways could not be read, and are learned anew: {Reason}", error.GetType().Name);
        }
    }

    private static int Count(BinaryReader file) => file.Read7BitEncodedInt() is var count and >= 0 and <= MostOfOne ? count : throw new InvalidDataException();

    private static void Write(BinaryWriter file, KnownWay way)
    {
        file.Write7BitEncodedInt(way.Flights);
        file.Write7BitEncodedInt(way.Day);
        file.Write((byte)Math.Round(way.Unseen * 255));
        file.Write7BitEncodedInt(way.Line.Length);
        var (lat, lon) = (0, 0);
        foreach (var spot in way.Line)
        {
            Write(file, spot.Lat, ref lat);
            Write(file, spot.Lon, ref lon);
        }
    }

    private static KnownWay ReadWay(BinaryReader file)
    {
        var (flights, day, unseen) = (file.Read7BitEncodedInt(), file.Read7BitEncodedInt(), file.ReadByte() / 255f);
        var line = new Spot[Count(file)];
        var (lat, lon) = (0, 0);
        for (var i = 0; i < line.Length; i++) line[i] = new Spot(Read(file, ref lat, 90), Read(file, ref lon, 180));
        return line.Length >= 2 && flights > 0 ? new KnownWay(line, flights, day, unseen) : throw new InvalidDataException();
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
