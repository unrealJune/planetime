using Planetime.Server.Geo;

namespace Planetime.Server.Tests;

public sealed class GeoTests
{
    private static Bbox Box(string text) => Bbox.TryParse(text, out var box) ? box : throw new ArgumentException(text);

    [Fact]
    public void A_viewport_may_cross_the_antimeridian()
    {
        var pacific = Box("170,-20,-170,10");
        Assert.Equal(20, pacific.Width);
        Assert.Equal(180, Math.Abs(pacific.CentreLon));
        Assert.True(pacific.Contains(0, 175));
        Assert.True(pacific.Contains(0, -175));
        Assert.False(pacific.Contains(0, 0));
        Assert.False(pacific.Contains(0, 165));

        // A map scrolled past the line reports the same place as 170 to 190.
        Assert.Equal(pacific, Box("170,-20,190,10"));
        Assert.Equal(new Bbox(-180, -60, 180, 70), Box("-200,-60,200,70"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1,2,3")]
    [InlineData("1,2,3,4,5")]
    [InlineData("a,b,c,d")]
    [InlineData("-85,40,-84,39")]
    [InlineData("-85,-91,-84,39")]
    [InlineData("NaN,38,-84,39")]
    [InlineData("-1000,38,-84,39")]
    public void Anything_else_is_refused(string? text) => Assert.False(Bbox.TryParse(text, out _));

    [Fact]
    public void A_circle_always_covers_its_viewport_with_room_to_spare()
    {
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var (lat, lon) = (random.NextDouble() * 130 - 65, random.NextDouble() * 360 - 180);
            var (high, wide) = (random.NextDouble() * 2.5, random.NextDouble() * 2.5);
            var view = Box(FormattableString.Invariant($"{lon - wide},{lat - high},{lon + wide},{lat + high}"));
            var circle = Circle.For(view, 250);
            Assert.True(circle.Covers(view), $"{view} {circle}");
        }
    }

    [Fact]
    public void Small_pans_and_neighbors_ask_for_the_same_circle()
    {
        var home = Circle.For(Box("-84.9,38.9,-84.4,39.2"), 250);
        Assert.Equal(50, home.RadiusNm);
        Assert.Equal(home, Circle.For(Box("-84.88,38.91,-84.38,39.21"), 250));
        Assert.Equal(home, Circle.For(Box("-84.95,38.88,-84.35,39.22"), 250));
    }

    [Theory]
    [InlineData("-125,25,-66,49")]
    [InlineData("-180,-85,180,85")]
    [InlineData("170,-50,-120,50")]
    public void A_viewport_too_big_for_one_circle_gets_the_largest_in_its_middle(string text)
    {
        var view = Box(text);
        var circle = Circle.For(view, 250);
        Assert.Equal(250, circle.RadiusNm);
        Assert.InRange(Sphere.Distance(circle.Lat, circle.Lon, view.CentreLat, view.CentreLon), 0, 15);
    }

    [Fact]
    public void Great_circles()
    {
        // JFK to Heathrow.
        Assert.InRange(Sphere.Distance(40.64, -73.78, 51.47, -0.45), 2985, 3000);
        Assert.InRange(Sphere.Bearing(40.64, -73.78, 51.47, -0.45), 50, 53);
        Assert.Equal(20, Sphere.Turn(350, 10), 6);
        // A point abeam the middle of a leg, one beyond its end.
        Assert.InRange(Sphere.DistanceToSegment(1, 5, 0, 0, 0, 10), 59, 61);
        Assert.InRange(Sphere.DistanceToSegment(0, 12, 0, 0, 0, 10), 119, 121);
    }
}
