using Planetime.Server.Geo;

namespace Planetime.Server.Tests;

public sealed class TilesTests
{
    [Theory]
    [InlineData(68, 6, 97, 36)]       // India
    [InlineData(-11, 35, 30, 60)]     // Europe
    [InlineData(150, -50, -150, -10)] // Across the date line
    [InlineData(-30, 60, 40, 84)]     // Far north, where degrees of longitude are short
    [InlineData(-180, -80, 180, 84)]  // All of it
    public void Every_place_in_a_view_is_well_inside_a_circle(double west, double south, double east, double north)
    {
        var view = new Bbox(west, south, east, north);
        var tiles = Tiles.Over(view, 250);
        Assert.Equal(tiles.Count, tiles.Distinct().Count());
        for (var lat = south; lat <= north; lat += 0.7)
        {
            for (var x = 0.0; x <= view.Width; x += 0.7)
            {
                var lon = Sphere.WrapLongitude(west + x);
                Assert.Contains(tiles, tile => Sphere.Distance(tile.Lat, tile.Lon, lat, lon) <= 250 - Tiles.MarginNm + 1);
            }
        }
    }

    [Fact]
    public void The_squares_of_the_net_are_in_their_circles_and_cover_the_world_once()
    {
        var tiles = Tiles.Over(new Bbox(-180, -85, 180, 85), 250);
        var squares = tiles.ConvertAll(tile => (tile, square: Tiles.SquareOf(tile)));
        Assert.All(squares, each => Assert.InRange(each.square.Furthest(each.tile.Lat, each.tile.Lon), 100, 250 - Tiles.MarginNm + 1));
        var random = new Random(3);
        for (var i = 0; i < 500; i++)
        {
            var (lat, lon) = (random.NextDouble() * 160 - 80, random.NextDouble() * 360 - 180);
            Assert.Single(squares, each => each.square.Contains(lat, lon));
        }
    }

    [Fact]
    public void The_net_stays_where_it_is_when_the_view_moves()
    {
        var before = Tiles.Over(new Bbox(68, 6, 97, 36), 250);
        var after = Tiles.Over(new Bbox(69, 7, 98, 37), 250);
        Assert.True(before.Intersect(after).Count() > before.Count * 0.7);
        Assert.InRange(before.Count, 25, 49);
    }
}
