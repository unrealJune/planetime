using System.Buffers;

namespace Planetime.Server.Feeds;

/// <summary>Trails as they are written to disk: only what changes from one point to the next, which takes half the space.</summary>
public static class PackedTrail
{
    private const long NoAltitude = -100_000;
    /// <summary>Seven bits in each.</summary>
    private const int LongestNumber = 10;

    public static byte[] Pack(ReadOnlySpan<TrailPoint> trail)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(trail.Length * 4 * LongestNumber);
        var (length, lastLon, lastLat, lastAltitude, lastAt) = (0, 0L, 0L, 0L, 0L);
        foreach (var point in trail)
        {
            Write((long)Math.Round(point.Lon * 1e6), ref lastLon);
            Write((long)Math.Round(point.Lat * 1e6), ref lastLat);
            Write(point.Altitude ?? NoAltitude, ref lastAltitude);
            Write(point.At, ref lastAt);
        }
        var packed = buffer.AsSpan(0, length).ToArray();
        ArrayPool<byte>.Shared.Return(buffer);
        return packed;

        void Write(long next, ref long last)
        {
            // Small numbers of either sign take few bytes this way.
            var change = (ulong)(next - last << 1 ^ next - last >> 63);
            last = next;
            for (; change > 127; change >>= 7) buffer[length++] = (byte)(change | 128);
            buffer[length++] = (byte)change;
        }
    }

    /// <summary>Null when the bytes are something else.</summary>
    public static TrailPoint[]? Unpack(byte[] packed)
    {
        // Every number ends with a byte below 128, and a point has four of them.
        var numbers = packed.Count(static value => value < 128);
        if (numbers % 4 != 0 || packed is [.., >= 128]) return null;
        var trail = new TrailPoint[numbers / 4];
        var (position, lon, lat, altitude, at) = (0, 0L, 0L, 0L, 0L);
        for (var i = 0; i < trail.Length; i++)
        {
            if (!Read(ref lon) || !Read(ref lat) || !Read(ref altitude) || !Read(ref at)) return null;
            if (Math.Abs(lon) > 180_000_000 || Math.Abs(lat) > 90_000_000 || at < 0) return null;
            trail[i] = new TrailPoint(lon / 1e6, lat / 1e6, altitude == NoAltitude ? null : (int)altitude, at);
        }
        return trail;

        bool Read(ref long last)
        {
            var change = 0UL;
            for (var bits = 0; bits < 7 * LongestNumber; bits += 7)
            {
                var next = packed[position++];
                change |= (ulong)(next & 127) << bits;
                if (next > 127) continue;
                last += (long)(change >> 1) ^ -(long)(change & 1);
                return true;
            }
            return false;
        }
    }
}
