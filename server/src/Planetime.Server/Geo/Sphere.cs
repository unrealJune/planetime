namespace Planetime.Server.Geo;

/// <summary>Great-circle arithmetic, in nautical miles and degrees true.</summary>
public static class Sphere
{
    private const double RadiusNm = 3440.065;

    public static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        var (a, b) = (double.DegreesToRadians(lat1), double.DegreesToRadians(lat2));
        var dLat = b - a;
        var dLon = double.DegreesToRadians(lon2 - lon1);
        var h = Square(Math.Sin(dLat / 2)) + Math.Cos(a) * Math.Cos(b) * Square(Math.Sin(dLon / 2));
        return 2 * RadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>The course to set out on from the first point towards the second.</summary>
    public static double Bearing(double lat1, double lon1, double lat2, double lon2)
    {
        var (a, b, dLon) = (double.DegreesToRadians(lat1), double.DegreesToRadians(lat2), double.DegreesToRadians(lon2 - lon1));
        var y = Math.Sin(dLon) * Math.Cos(b);
        var x = Math.Cos(a) * Math.Sin(b) - Math.Sin(a) * Math.Cos(b) * Math.Cos(dLon);
        return (double.RadiansToDegrees(Math.Atan2(y, x)) + 360) % 360;
    }

    /// <summary>Where somebody is after a distance, having set out on a course and gone straight on.</summary>
    public static (double Lat, double Lon) Ahead(double lat, double lon, double course, double distanceNm)
    {
        var (sinLat, cosLat) = Math.SinCos(double.DegreesToRadians(lat));
        var (sinFar, cosFar) = Math.SinCos(distanceNm / RadiusNm);
        var (sinCourse, cosCourse) = Math.SinCos(double.DegreesToRadians(course));
        var sinTo = Math.Clamp(sinLat * cosFar + cosLat * sinFar * cosCourse, -1, 1);
        var turned = Math.Atan2(sinCourse * sinFar * cosLat, cosFar - sinLat * sinTo);
        return (double.RadiansToDegrees(Math.Asin(sinTo)), WrapLongitude(lon + double.RadiansToDegrees(turned)));
    }

    /// <summary>How far a point lies from the great-circle segment between two others.</summary>
    public static double DistanceToSegment(double lat, double lon, double fromLat, double fromLon, double toLat, double toLon) =>
        Along(lat, lon, fromLat, fromLon, toLat, toLon).Aside;

    /// <summary>The place on a great-circle segment that is nearest to a point: how far along it is, and how far from the point.</summary>
    public static (double Along, double Aside) Along(double lat, double lon, double fromLat, double fromLon, double toLat, double toLon)
    {
        var fromStart = Distance(fromLat, fromLon, lat, lon);
        var length = Distance(fromLat, fromLon, toLat, toLon);
        if (length < 0.1) return (0, fromStart);

        var angle = double.DegreesToRadians(Bearing(fromLat, fromLon, lat, lon) - Bearing(fromLat, fromLon, toLat, toLon));
        var cross = Math.Asin(Math.Sin(fromStart / RadiusNm) * Math.Sin(angle));
        var along = Math.Atan2(Math.Sin(fromStart / RadiusNm) * Math.Cos(angle), Math.Cos(fromStart / RadiusNm)) * RadiusNm;
        if (along < 0) return (0, fromStart);
        return along > length ? (length, Distance(lat, lon, toLat, toLon)) : (along, Math.Abs(cross) * RadiusNm);
    }

    /// <summary>The smaller angle between two headings, 0 to 180.</summary>
    public static double Turn(double a, double b)
    {
        var difference = Math.Abs(a - b) % 360;
        return difference > 180 ? 360 - difference : difference;
    }

    /// <summary>The shorter way round from one heading to another, -180 to 180. To the right is positive.</summary>
    public static double TurnFrom(double heading, double to) => ((to - heading) % 360 + 540) % 360 - 180;

    /// <summary>A longitude in the range -180 to 180.</summary>
    public static double WrapLongitude(double lon) => lon is >= -180 and <= 180 ? lon : ((lon + 180) % 360 + 360) % 360 - 180;

    private static double Square(double value) => value * value;
}
