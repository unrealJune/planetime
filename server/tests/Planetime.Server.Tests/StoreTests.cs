using System.Text;
using System.Text.Json;
using Planetime.Server.Feeds;
using Planetime.Server.Reference;

namespace Planetime.Server.Tests;

public sealed class StoreTests
{
    private readonly FakeClock _clock = new();
    private readonly AircraftStore _store;

    public StoreTests() => _store = new AircraftStore(_clock, new Estimates(new Borders([])));

    private void See(double lat, double lon, int? altitude = 10_000, string? callsign = "DAL1", int? speed = null) => _store.Apply([new Aircraft
    {
        Hex = "a44cfd", Callsign = callsign, Shape = "jet", Lat = lat, Lon = lon, Altitude = altitude, Speed = speed, PositionAt = _clock.Ms,
    }], _clock.Ms);

    private IReadOnlyList<TrailPoint> Trail => _store.Find("a44cfd")!.Trail;

    [Fact]
    public void A_straight_path_keeps_its_ends_and_a_turn_keeps_its_corner()
    {
        for (var i = 0; i <= 10; i++)
        {
            See(39 + i * 0.01, -84);
            _clock.Pass(5);
        }
        Assert.Equal(2, Trail.Count);

        for (var i = 1; i <= 5; i++)
        {
            See(39.1, -84 + i * 0.013);
            _clock.Pass(5);
        }
        Assert.Equal(3, Trail.Count);
        Assert.Equal((-84, 39.1), (Trail[1].Lon, Trail[1].Lat));
    }

    [Fact]
    public void Standing_still_adds_nothing()
    {
        for (var i = 0; i < 10; i++)
        {
            See(39, -84);
            _clock.Pass(5);
        }
        Assert.Single(Trail);
    }

    [Fact]
    public void One_impossible_position_is_ignored_and_a_lasting_one_starts_over()
    {
        See(39, -84);
        _clock.Pass(8);
        See(50, 10);
        _clock.Pass(8);
        See(39.02, -84);
        Assert.Equal(2, Trail.Count);
        Assert.DoesNotContain(Trail, point => point.Lat > 45);

        for (var i = 0; i < 3; i++)
        {
            _clock.Pass(8);
            See(50 + i * 0.02, 10);
        }
        Assert.All(Trail, point => Assert.True(point.Lat > 45));
    }

    [Fact]
    public void A_new_callsign_is_a_new_flight_and_a_missing_one_is_not()
    {
        See(39, -84);
        _clock.Pass(10);
        See(39.02, -84, callsign: null);
        Assert.Equal("DAL1", _store.Find("a44cfd")!.Aircraft.Callsign);
        Assert.Equal(2, Trail.Count);
        _clock.Pass(10);
        See(39.04, -84, callsign: "DAL2");
        Assert.Single(Trail);
    }

    [Fact]
    public void A_trail_has_a_largest_size_and_aircraft_are_forgotten_after_an_hour()
    {
        for (var i = 0; i < 3000; i++)
        {
            See(39 + (i % 2) * 0.01, -84 + i * 0.01);
            _clock.Pass(10);
        }
        Assert.InRange(Trail.Count, 200, 500);

        _clock.Pass(TimeSpan.FromMinutes(61));
        _store.Apply([], _clock.Ms);
        Assert.Null(_store.Find("a44cfd"));
    }

    [Theory]
    [InlineData(5.5, -10, 36_000, "DAL1", 3)] // New York to Ireland without a receiver.
    [InlineData(5.5, -10, 36_000, null, 3)] // Its callsign comes in a message of its own, a little later.
    [InlineData(5.5, -10, 36_000, "DAL2", 1)]
    [InlineData(5.5, -70, 36_000, "DAL1", 1)] // It has been on the ground, or it would be further.
    [InlineData(5.5, -10, 4_000, "DAL1", 1)] // It was landing when it was last heard.
    [InlineData(13, 60, 36_000, "DAL1", 1)] // Nobody flies over an ocean for that long.
    public void Over_an_ocean_it_stays_the_same_flight(double hours, double lon, int lastAltitude, string? callsign, int points)
    {
        See(42, -71, altitude: lastAltitude, speed: 480);
        _clock.Pass(60);
        See(42.1, -70.9, altitude: lastAltitude, speed: 480);
        _clock.Pass(TimeSpan.FromHours(hours / 2));
        _store.Apply([], _clock.Ms);
        Assert.Null(_store.Find("a44cfd"));
        _clock.Pass(TimeSpan.FromHours(hours / 2));
        See(53, lon, altitude: 38_000, callsign: callsign, speed: 470);
        Assert.Equal(points, Trail.Count);
    }

    private static TrailPoint At(double lon, double lat, long at) => new(lon, lat, 35_000, at);

    [Fact]
    public void Somebody_elses_points_go_before_the_first_and_into_the_holes()
    {
        var start = _clock.Ms;
        See(50, 0, altitude: 35_000);
        _clock.Pass(60);
        See(50.1, 0.1, altitude: 35_000);
        _clock.Pass(TimeSpan.FromMinutes(30));
        See(53, 3, altitude: 35_000);
        Assert.False(_store.Find("a44cfd")!.PastAsked);

        _store.Complete("a44cfd", "DAL1", [
            At(-4, 47, start - 1_800_000), At(-2, 48.5, start - 900_000),
            At(0.05, 50.05, start + 30_000), // Nothing is missing there.
            At(1.5, 51.5, start + 900_000),
            At(9, 53, start + 3_600_000)]); // After the last of ours it has nothing to say.
        Assert.Equal([-4, -2, 0, 0.1, 1.5, 3], Trail.Select(point => point.Lon));
        Assert.True(_store.Find("a44cfd")!.PastAsked);

        // The next flight has a past of its own.
        _clock.Pass(60);
        See(53.1, 3.1, callsign: "DAL2");
        Assert.False(_store.Find("a44cfd")!.PastAsked);
        // And an answer that comes too late is about another flight.
        _store.Complete("a44cfd", "DAL1", [At(-4, 47, start)]);
        Assert.Single(Trail);
    }

    [Fact]
    public void A_past_that_cannot_be_its_own_is_left_out()
    {
        See(50, 0, altitude: 35_000);
        _store.Complete("a44cfd", "DAL1", [At(-120, 30, _clock.Ms - 600_000)]);
        Assert.Single(Trail);
        Assert.True(_store.Find("a44cfd")!.PastAsked);
    }

    [Theory]
    [InlineData(-179.999999, -89.999999, null, 0)]
    [InlineData(180, 90, -1_200, 1_798_828_818_123)]
    [InlineData(-84.6012, 39.2234, 60_000, 4_102_444_800_999)]
    [InlineData(0, 0, 0, 1)]
    public void A_point_keeps_all_it_is_given_in_16_bytes(double lon, double lat, int? altitude, long at)
    {
        var point = new TrailPoint(lon, lat, altitude, at);
        Assert.Equal((lon, lat, altitude, at), (point.Lon, point.Lat, point.Altitude, point.At));
        Assert.Equal(16, System.Runtime.CompilerServices.Unsafe.SizeOf<TrailPoint>());
        TrailPoint[] trail = [point, new(8.5, 50.033333, null, at + 1), new(-8.5, -50, 35_000, at + 250_123), point];
        Assert.Equal(trail, PackedTrail.Unpack(PackedTrail.Pack(trail)));
    }

    [Theory]
    [InlineData("gICAgICAgICAgICAgIA=")] // A number that never ends.
    [InlineData("AgIC")]
    [InlineData("/////w//////D///AgI=")]
    public void Nonsense_is_no_trail(string packed) => Assert.Null(PackedTrail.Unpack(Convert.FromBase64String(packed)));

    [Fact]
    public void Flying_straight_takes_few_bytes()
    {
        var trail = Enumerable.Range(0, 100).Select(i => new TrailPoint(8 + i * 0.3, 50 + i * 0.1, 36_000, _clock.Ms + i * 180_000)).ToArray();
        Assert.InRange(PackedTrail.Pack(trail).Length, 100, 1_050);
        Assert.Equal([], PackedTrail.Unpack([])!);
    }
}

public sealed class ReadsbTests
{
    private static Task<List<Aircraft>> Read(string json, long receivedAt = 1_798_828_818_500) =>
        Readsb.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)), new AircraftTypes(), receivedAt, TestContext.Current.CancellationToken);

    [Fact]
    public async Task It_reads_what_really_comes()
    {
        var aircraft = await Read("""
            {"ac":[
            {"hex":"a52911","type":"adsb_icao","flight":"RPA4540 ","r":"N431YX","t":"E75L","alt_baro":26000,"alt_geom":26075,"gs":334.4,"track":339.89,"baro_rate":0,"squawk":"7122","emergency":"none","category":"A3","nav_modes":["autopilot","vnav","tcas"],"lat":39.104252,"lon":-85.012390,"nic":8,"seen_pos":0.469,"mlat":[],"tisb":[],"seen":0.2,"rssi":-23.9},
            {"hex":"a5a90a","type":"adsb_icao","flight":"LXJ464  ","r":"N464FX","t":"GLF4","alt_baro":"ground","gs":9.2,"squawk":"1200","category":"A2","lat":39.10984,"lon":-84.417288,"seen_pos":1.1},
            {"hex":"ae1234","flight":"","t":"C17","dbFlags":1,"alt_geom":31000,"squawk":"7700","category":"A5","lat":39,"lon":-84},
            {"hex":"a00001","flight":"N1      ","seen":12}
            ],"msg":"No error","now":1798828818001,"total":4}
            """);

        Assert.Equal(3, aircraft.Count);
        Assert.Equal(new Aircraft
        {
            Hex = "a52911", Callsign = "RPA4540", Registration = "N431YX", TypeCode = "E75L", Shape = "regional", Outline = "smalljet", Lat = 39.10425, Lon = -85.01239,
            Track = 339.9, Altitude = 26000, Speed = 334, VerticalRate = 0, PositionAt = 1_798_828_817_532,
        }, aircraft[0]);
        Assert.Equal((true, (int?)null, (double?)null), (aircraft[1].OnGround, aircraft[1].Altitude, aircraft[1].Track));
        Assert.Equal((null, "heavy", true, "general", (int?)31000), (aircraft[2].Callsign, aircraft[2].Shape, aircraft[2].Military, aircraft[2].Emergency, aircraft[2].Altitude));
    }

    [Fact]
    public async Task Seconds_are_understood_and_a_clock_ahead_of_ours_is_not_believed()
    {
        Assert.Equal(1_798_828_818_000, (await Read("""{"aircraft":[{"hex":"a","lat":1,"lon":2}],"now":1798828818.0}"""))[0].PositionAt);
        Assert.Equal(1_798_828_818_500, (await Read("""{"ac":[{"hex":"a","lat":1,"lon":2}],"now":1798828899000}"""))[0].PositionAt);
    }

    [Theory]
    [InlineData("A5", null, "heavy")]
    [InlineData("A3", "B77W", "heavy")]
    [InlineData("A3", "B738", "jet")]
    [InlineData("A3", "CRJ9", "regional")]
    [InlineData("A3", "DH8D", "turboprop")]
    [InlineData("A2", "AT76", "turboprop")]
    [InlineData("A1", "C172", "light")]
    [InlineData("A1", null, "light")]
    [InlineData("A7", null, "helicopter")]
    [InlineData("A1", "R44", "helicopter")]
    [InlineData("B1", null, "glider")]
    [InlineData("B2", null, "balloon")]
    [InlineData("B6", null, "drone")]
    [InlineData("C1", null, "vehicle")]
    [InlineData("C2", "B738", "vehicle")]
    [InlineData(null, null, "unknown")]
    public void Every_aircraft_gets_a_silhouette(string? category, string? type, string shape) =>
        Assert.Equal(shape, Shapes.Of(category, new AircraftTypes().Find(type)));

    [Theory]
    [InlineData("A3", "B789", "b787")]
    [InlineData("A3", "B738", null)]
    [InlineData("A3", "CRJ9", "crj")]
    [InlineData("A3", "DH8D", "dash8")]
    [InlineData("A3", null, null)]
    [InlineData("C2", "B789", null)]
    public void Some_types_have_an_outline_of_their_own(string category, string? code, string? outline)
    {
        var type = new AircraftTypes().Find(code);
        Assert.Equal(outline, Shapes.OutlineOf(Shapes.Of(category, type), type));
    }

    [Fact]
    public void There_is_a_drawing_of_every_silhouette()
    {
        using var sprites = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets/map/sprites/planetime.json")));
        Assert.All(new AircraftTypes().All.SelectMany(type => new[] { type.Shape, type.Outline }).OfType<string>().Distinct(),
            name => Assert.True(sprites.RootElement.TryGetProperty($"plane-{name}", out _), name));
    }
}
