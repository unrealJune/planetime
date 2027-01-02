using Planetime.Server.Feeds;
using Planetime.Server.Geo;

namespace Planetime.Server.Tests;

public sealed class ThinningTests
{
    private static readonly Bbox Europe = new(-30, 30, 40, 65);

    private static List<Aircraft> Crowd(int count, int seed = 5)
    {
        var random = new Random(seed);
        // Most of them over Germany, and some everywhere else.
        return [.. Enumerable.Range(0, count).Select(i => new Aircraft
        {
            Hex = $"{i:x6}", Shape = "jet", PositionAt = 1, Altitude = random.Next(0, 42) * 1_000,
            Lat = i % 10 == 0 ? 30 + random.NextDouble() * 35 : 48 + random.NextDouble() * 5, Lon = i % 10 == 0 ? -30 + random.NextDouble() * 70 : 6 + random.NextDouble() * 8,
        })];
    }

    private static HashSet<string> Thin(List<Aircraft> aircraft, Bbox view) => [.. Thinning.Thin(aircraft, view, 1_500).Select(each => each.Hex)];

    [Fact]
    public void Where_there_is_room_for_all_nobody_is_left_out()
    {
        var shown = Thinning.Thin(Crowd(1_500), Europe, 1_500).ToList();
        Assert.Equal(1_500, shown.Count);
        Assert.Equal(shown.OrderByDescending(aircraft => aircraft.Altitude), shown);
    }

    [Fact]
    public void A_crowd_makes_room_for_those_who_fly_alone()
    {
        var crowd = Crowd(6_000);
        var shown = Thin(crowd, Europe);
        Assert.Equal(1_500, shown.Count);
        var alone = crowd.FindAll(aircraft => aircraft.Lon is < 0 or > 20);
        Assert.InRange(alone.Count(aircraft => shown.Contains(aircraft.Hex)) / (double)alone.Count, 0.95, 1);
        // In the crowd the highest stay.
        var over = crowd.FindAll(aircraft => aircraft is { Lat: > 49 and < 52, Lon: > 7 and < 13 });
        Assert.True(over.Where(aircraft => shown.Contains(aircraft.Hex)).Average(aircraft => aircraft.Altitude) > over.Average(aircraft => aircraft.Altitude) + 8_000);
    }

    [Fact]
    public void Moving_the_map_or_waiting_a_little_swaps_hardly_anybody()
    {
        var crowd = Crowd(6_000);
        var shown = Thin(crowd, Europe);
        // The server thins out what is in the view, and here that is the same crowd for both.
        Assert.Equal(shown, Thin(crowd, new Bbox(Europe.West + 1.3, Europe.South - 0.7, Europe.East + 1.3, Europe.North - 0.7)));
        // Ten seconds later everybody is a mile further on, and a few feet up or down.
        var random = new Random(1);
        var later = crowd.ConvertAll(aircraft => aircraft with { Lon = aircraft.Lon + 0.03, Altitude = aircraft.Altitude + random.Next(-50, 50) });
        Assert.InRange(Thin(later, Europe).Count(shown.Contains), 1_350, 1_500);
    }

    [Fact]
    public void The_poles_and_the_date_line_are_places_too()
    {
        List<Aircraft> aircraft = [.. Enumerable.Range(0, 2_000).Select(i => new Aircraft { Hex = $"{i:x6}", Shape = "jet", PositionAt = 1, Lat = i % 2 == 0 ? 90 : -90, Lon = i % 3 == 0 ? 180 : -180 })];
        Assert.Equal(1_500, Thin(aircraft, new Bbox(-180, -90, 180, 90)).Count);
    }
}
