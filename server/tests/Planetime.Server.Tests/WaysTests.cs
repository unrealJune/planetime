using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Ways;

namespace Planetime.Server.Tests;

/// <summary>What is learned from flights that are over, and what it is good for.</summary>
public sealed class WaysTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    /// <summary>On the way from Frankfurt to Madrid, and well to the north of the straight line.</summary>
    private static readonly (double Lat, double Lon)[] North = [(49.2, 4), (47, -1)];
    private static readonly (double Lat, double Lon)[] South = [(46, 6.5), (42.5, 2)];
    private static readonly Leg ToMadrid = Leg("EDDF", "LEMD");

    private readonly string _dir = Directory.CreateTempSubdirectory("planetime-ways-").FullName;
    private readonly FakeClock _clock = new();
    private readonly KnownWays _known;

    public WaysTests() => _known = new KnownWays(FeedRig.Airports, _clock);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Leg Leg(string from, string to) => new(FeedRig.Airports.Find(from)!, FeedRig.Airports.Find(to)!);

    /// <summary>A flight at 450 knots over some places, seen every so often. It climbs and descends over 100 miles.</summary>
    private static List<TrailPoint> Fly(Leg leg, (double Lat, double Lon)[] over, double everyMinutes = 5, double from = 0, double to = 1, double asideNm = 0, long began = 1_798_800_000_000)
    {
        Spot[] line =
        [
            new((float)leg.Origin.Lat, (float)leg.Origin.Lon),
            .. over.Select(place => new Spot((float)(place.Lat + asideNm / 60), (float)place.Lon)),
            new((float)leg.Destination.Lat, (float)leg.Destination.Lon),
        ];
        var length = Lines.Length(line);
        List<TrailPoint> trail = [];
        for (var at = length * from; ; at = Math.Min(at + everyMinutes * 7.5, length * to))
        {
            var (lat, lon, _) = Lines.Onward(line, 0, 0, at);
            trail.Add(new TrailPoint(lon, lat, (int)Math.Clamp(Math.Min(at, length - at) * 350 + 500, 500, 35_000), began + (long)(at / 450 * 3_600_000)));
            if (at >= length * to) break;
        }
        return trail;
    }

    private void Learn(Leg leg, (double Lat, double Lon)[] over, int flights = 2)
    {
        for (var i = 0; i < flights; i++) Assert.True(_known.Learn(leg, Fly(leg, over, asideNm: i)));
    }

    private static double Off((double Lat, double Lon) a, (double Lat, double Lon) b) => Sphere.Distance(a.Lat, a.Lon, b.Lat, b.Lon);

    [Fact]
    public void A_flight_goes_on_as_those_before_it_have()
    {
        Learn(ToMadrid, North);
        var followed = _known.Onward(ToMadrid, 49.2, 4, 265)!;
        Assert.Equal(2, followed.Flights);
        // The corner over Brittany is 245 miles on, and the straight way to Madrid leaves it far to the right.
        var there = followed.After(Off(North[0], North[1]));
        // Seen every five minutes, so the corner is cut.
        Assert.InRange(Off((there.Lat, there.Lon), North[1]), 0, 6);
        Assert.InRange(Sphere.DistanceToSegment(there.Lat, there.Lon, 49.2, 4, ToMadrid.Destination.Lat, ToMadrid.Destination.Lon), 40, 200);
        Assert.Equal(Off(North[0], North[1]) + Off(North[1], (ToMadrid.Destination.Lat, ToMadrid.Destination.Lon)), followed.RemainingNm, 3.0);
    }

    [Fact]
    public void Somebody_beside_the_way_comes_back_to_it_little_by_little()
    {
        Learn(ToMadrid, North);
        var followed = _known.Onward(ToMadrid, 49.35, 4, 265)!;
        double Aside(double after) => followed.After(after) is var (lat, lon, _) ? Lines.Nearest(_known.Of("EDDF", "LEMD")[0].Line, lat, lon).AsideNm : 0;
        Assert.Equal(9, Aside(0), 1.5);
        Assert.InRange(Aside(60), 2, 5);
        Assert.InRange(Aside(200), 0, 1);
    }

    [Fact]
    public void One_flight_is_not_a_way_and_two_different_ones_are_not_either()
    {
        Learn(ToMadrid, North, flights: 1);
        Assert.Null(_known.Onward(ToMadrid, 49.2, 4, 265));
        Learn(ToMadrid, South, flights: 1);
        Assert.Equal(2, _known.Of("EDDF", "LEMD").Count);
        Assert.Null(_known.Onward(ToMadrid, 49.2, 4, 265));
        Assert.Null(_known.Onward(Leg("LEMD", "EDDF"), 49.2, 4, 85));
    }

    [Fact]
    public void Of_several_ways_it_takes_the_one_that_it_is_on()
    {
        Learn(ToMadrid, North, flights: 5);
        Learn(ToMadrid, South, flights: 2);
        Assert.Equal([5, 2], _known.Of("EDDF", "LEMD").Select(way => way.Flights));
        Assert.Equal(5, _known.Onward(ToMadrid, 49.2, 4, 265)!.Flights);
        Assert.Equal(2, _known.Onward(ToMadrid, 46, 6.5, 220)!.Flights);
        // Right after takeoff nobody can tell, and most go that way.
        Assert.Equal(5, _known.Onward(ToMadrid, 50.1, 8.7, 70)!.Flights);
    }

    [Theory]
    [InlineData(51.5, 4, 265.0)] // Far from any way.
    [InlineData(49.2, 4, 90.0)] // On it, and heading home.
    [InlineData(40.55, -3.5, 220.0)] // About to land.
    public void Whoever_is_on_no_way_is_not_followed(double lat, double lon, double track)
    {
        Learn(ToMadrid, North);
        Assert.Null(_known.Onward(ToMadrid, lat, lon, track));
    }

    [Fact]
    public void The_line_to_draw_goes_from_the_aircraft_to_the_airport_and_over_the_date_line()
    {
        var leg = Leg("RJAA", "KSFO");
        Learn(leg, [(45, 165), (47, -165), (42, -135)]);
        var line = _known.Onward(leg, 46.8, 178, 85)!.Draw();
        Assert.InRange(line.Count, 10, 60);
        Assert.Equal([178, 46.8], line[0]);
        Assert.Equal(leg.Destination.Lon, line[^1][0], 0.001);
        Assert.All(line, place => Assert.InRange(place[0], -180, 180));
        // No piece is long enough to look straight on a map, and none goes round the world.
        Assert.All(line.Zip(line.Skip(1)), pair => Assert.InRange(Off((pair.First[1], pair.First[0]), (pair.Second[1], pair.Second[0])), 0, 160));

        var back = _known.Back(leg, 46.8, 178, 85)!.Draw();
        Assert.Equal([178, 46.8], back[0]);
        Assert.Equal(leg.Origin.Lon, back[^1][0], 0.001);
    }

    [Fact]
    public void A_way_that_was_seen_better_takes_the_place_of_the_old_one()
    {
        // Nobody listens over the middle of it.
        var hole = Fly(ToMadrid, North).Where(point => point.Lon is > 3 or < -0.9).ToList();
        Assert.True(_known.Learn(ToMadrid, hole));
        var before = Assert.Single(_known.Of("EDDF", "LEMD"));
        Assert.InRange(before.Unseen, 0.2, 0.5);
        Learn(ToMadrid, North, flights: 1);
        var after = Assert.Single(_known.Of("EDDF", "LEMD"));
        Assert.Equal((2, 0f), (after.Flights, after.Unseen));
        // And one that was seen less counts, but shows nothing new.
        Assert.True(_known.Learn(ToMadrid, hole));
        Assert.Equal((3, 0f), (_known.Of("EDDF", "LEMD")[0].Flights, _known.Of("EDDF", "LEMD")[0].Unseen));
    }

    [Fact]
    public void What_is_no_example_is_not_learned()
    {
        Assert.False(_known.Learn(ToMadrid, Fly(ToMadrid, North, from: 0.4)));
        Assert.False(_known.Learn(ToMadrid, Fly(ToMadrid, North, to: 0.6)));
        // It went to Copenhagen first.
        Assert.False(_known.Learn(ToMadrid, Fly(ToMadrid, [(55.6, 12.6), .. North])));
        Assert.False(_known.Learn(ToMadrid, [Fly(ToMadrid, North)[0], Fly(ToMadrid, North)[^1]]));
        Assert.False(_known.Learn(ToMadrid, []));
        Assert.Equal(0, _known.Pairs);
        // The first and the last miles may be missing.
        Assert.True(_known.Learn(ToMadrid, Fly(ToMadrid, North, from: 0.1, to: 0.9)));
    }

    [Fact]
    public void Old_ways_are_forgotten_and_there_are_never_too_many_of_a_pair()
    {
        for (var i = 0; i < 9; i++) Learn(ToMadrid, [(44 + i, 2)], flights: i == 0 ? 3 : 1);
        var ways = _known.Of("EDDF", "LEMD");
        Assert.Equal(6, ways.Count);
        Assert.Contains(ways, way => way.Flights == 3);
        _clock.Pass(TimeSpan.FromDays(190));
        Learn(ToMadrid, North);
        _clock.Pass(TimeSpan.FromDays(20));
        _known.Tidy();
        Assert.Equal(2, Assert.Single(_known.Of("EDDF", "LEMD")).Flights);
        _clock.Pass(TimeSpan.FromDays(200));
        _known.Tidy();
        Assert.Equal(0, _known.Pairs);
    }

    [Fact]
    public void It_survives_a_restart_in_little_space()
    {
        var file = new WaysFile(new ServerOptions { DataDir = _dir }, NullLogger<WaysFile>.Instance);
        Learn(ToMadrid, North, flights: 3);
        Learn(Leg("RJAA", "KSFO"), [(45, 165), (47, -165), (42, -135)]);
        for (var i = 0; i < 2; i++) _known.LearnCallsign("DLH1800", ToMadrid);
        file.Save(_known);
        Assert.InRange(new FileInfo(Path.Combine(_dir, "ways.gz")).Length, 50, 400);

        var again = new KnownWays(FeedRig.Airports, _clock);
        file.Load(again);
        Assert.Equal((2, 1), (again.Pairs, again.Callsigns));
        var (mine, theirs) = (_known.Of("RJAA", "KSFO")[0], again.Of("RJAA", "KSFO")[0]);
        Assert.Equal((mine.Flights, mine.Day, mine.Line.Length), (theirs.Flights, theirs.Day, theirs.Line.Length));
        Assert.All(mine.Line.Zip(theirs.Line), pair => Assert.InRange(Lines.Distance(pair.First, pair.Second), 0, 0.06));
        Assert.Equal("LEMD", Assert.Single(again.LegsOf("DLH1800")).Destination.Icao);
    }

    [Fact]
    public void A_broken_file_costs_what_was_learned_and_nothing_else()
    {
        var file = new WaysFile(new ServerOptions { DataDir = _dir }, NullLogger<WaysFile>.Instance);
        var path = Path.Combine(_dir, "ways.gz");
        Learn(ToMadrid, North);
        file.Save(_known);
        var good = File.ReadAllBytes(path);
        static byte[] Packed(byte[] content)
        {
            using var to = new MemoryStream();
            using (var gzip = new GZipStream(to, CompressionLevel.Fastest)) gzip.Write(content);
            return to.ToArray();
        }
        foreach (var bad in new[] { [], good[..(good.Length / 2)], [1, 2, 3], Packed([1, 0, 0, 0]), Packed([2, 0, 0, 0, 0, 0]), Packed([1, 0, 0, 0, 255, 255, 255, 255, 7, 4, 69]), Packed([1, 0, 0, 0, 1, 1, 65, 1, 66, 1, 2, 9, 0, 2, 255, 255, 255, 127, 0, 0, 0, 0]) })
        {
            File.WriteAllBytes(path, bad);
            var empty = new KnownWays(FeedRig.Airports, _clock);
            file.Load(empty);
            Assert.Equal(0, empty.Pairs);
        }
    }

    [Fact]
    public void Estimates_follow_the_usual_way()
    {
        Learn(ToMadrid, North);
        var jet = new Aircraft
        {
            Hex = "3c4b26", Callsign = "DLH1800", Shape = "jet", Lat = 49.2, Lon = 4, Track = 255, Speed = 450, Altitude = 36_000, VerticalRate = 0, PositionAt = _clock.Ms,
        };
        for (var i = 0; i < 2; i++) _known.LearnCallsign("DLH1800", ToMadrid);
        var rig = new FeedRig();
        rig.Itineraries.Want([jet], lookedAt: true);
        var estimates = new Estimates(new Borders([]), rig.Itineraries, _known);
        for (var i = 0; i < 100 && !rig.Itineraries.TryFind("DLH1800", out _); i++) Thread.Sleep(20);

        var way = estimates.WayOf(jet)!;
        Assert.Equal("LEMD", way.Destination!.Icao);
        var there = estimates.At(jet, 0, way, _clock.Ms + 30 * 60_000)!;
        var (lat, lon, _) = way.Usual!.After(225);
        Assert.InRange(Off((there.Lat, there.Lon), (lat, lon)), 0, 0.1);
        Assert.InRange(Lines.Nearest(_known.Of("EDDF", "LEMD")[0].Line, there.Lat, there.Lon).AsideNm, 0, 3);
        Assert.InRange(there.Track!.Value, 235, 265);
    }

    // ---------------------------------------------------------------- in a running server

    private const string Hex = "3c4b26";

    private TestApp App(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string> { ["Routes:Learn"] = "true" };
        foreach (var (key, value) in more) settings[key] = value;
        var app = new TestApp(settings: settings);
        app.Routes.Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/DLH-all.csv", StringComparison.Ordinal)
            ? FakeNet.Csv("Callsign,Code,Number,AirlineCode,AirportCodes\nDLH1800,DLH,1800,DLH,EDDF-LEMD\n")
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        return app;
    }

    private static Learner LearnerOf(TestApp app) => app.Services.GetServices<IHostedService>().OfType<Learner>().Single();

    /// <summary>A whole flight goes by, seen by a source that is asked every few minutes.</summary>
    private static async Task WatchAsync(TestApp app, string hex, string callsign, List<TrailPoint> flight, bool military = false)
    {
        var store = app.Services.GetRequiredService<AircraftStore>();
        store.KeepFinished = true;
        // The day after the last one.
        app.Clock.Pass(TimeSpan.FromHours(20));
        var began = app.Clock.Now;
        foreach (var point in flight)
        {
            app.Clock.Now = began + TimeSpan.FromMilliseconds(point.At - flight[0].At);
            store.Apply([new Aircraft { Hex = hex, Callsign = callsign, Registration = "D-AIMA", Shape = "jet", Lat = point.Lat, Lon = point.Lon, Track = 240, Speed = 450, Altitude = point.Altitude, PositionAt = app.Clock.Ms, Military = military }], app.Clock.Ms);
        }
        await LearnerOf(app).StepAsync(Cancel);
        app.Clock.Pass(TimeSpan.FromMinutes(16));
        await LearnerOf(app).StepAsync(Cancel);
    }

    private static async Task<JsonElement> Open(TestApp app, double lat, double lon, string callsign = "DLH1800", object? altitude = null)
    {
        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c9999", lat, lon, callsign, altitude, track: 255)]);
        var client = app.Client();
        (await client.GetAsync(FormattableString.Invariant($"/api/v1/aircraft?bbox={lon - 1},{lat - 1},{lon + 1},{lat + 1}"), Cancel)).EnsureSuccessStatusCode();
        return await client.GetFromJsonAsync<JsonElement>("/api/v1/aircraft/3c9999", Cancel);
    }

    [Fact]
    public async Task After_two_flights_the_third_shows_where_it_came_from_and_how_it_goes_on()
    {
        using var app = App(("OpenSky:Enabled", "true"));
        for (var i = 0; i < 2; i++) await WatchAsync(app, Hex, "DLH1800", Fly(ToMadrid, North, asideNm: i));
        Assert.Equal(2, Assert.Single(app.Services.GetRequiredService<KnownWays>().Of("EDDF", "LEMD")).Flights);

        var detail = await Open(app, 49.15, 3.8);
        var usual = detail.GetProperty("usual");
        double[][] Line(string name) => [.. usual.GetProperty(name).EnumerateArray().Select(place => place.EnumerateArray().Select(number => number.GetDouble()).ToArray())];
        var (before, ahead) = (Line("before"), Line("ahead"));
        Assert.Equal(2, usual.GetProperty("flights").GetInt32());
        double[] ends = [ToMadrid.Origin.Lon, 3.8, 3.8, ToMadrid.Destination.Lon];
        Assert.All(ends.Zip([before[0][0], before[^1][0], ahead[0][0], ahead[^1][0]]), pair => Assert.Equal(pair.First, pair.Second, 0.001));
        Assert.InRange(Lines.Nearest(ahead.Select(place => new Spot((float)place[1], (float)place[0])).ToArray(), North[1].Lat, North[1].Lon).AsideNm, 0, 7);
        var straight = Off((49.15, 3.8), (ToMadrid.Destination.Lat, ToMadrid.Destination.Lon));
        Assert.InRange(detail.GetProperty("progress").GetProperty("remainingNm").GetDouble(), straight + 20, straight + 80);

        // What is usual is known here, so nobody else has to be asked.
        await Task.Delay(100, Cancel);
        Assert.Empty(app.OpenSky.Asked);
        // And where nothing is, they are.
        await Open(app, 52, 20);
        await FeedRig.Until(() => app.OpenSky.Asked.Count > 0);
    }

    [Theory]
    [InlineData("DLH1800", "ground")]
    [InlineData("DLH77", 35000)]
    public async Task Without_a_route_and_on_the_ground_nothing_is_usual(string callsign, object altitude)
    {
        using var app = App();
        for (var i = 0; i < 2; i++) await WatchAsync(app, Hex, "DLH1800", Fly(ToMadrid, North));
        Assert.Equal(JsonValueKind.Null, (await Open(app, 49.15, 3.8, callsign, altitude)).GetProperty("usual").ValueKind);
    }

    [Fact]
    public async Task Where_a_callsign_goes_is_learned_when_no_file_says_so()
    {
        using var app = App();
        for (var i = 0; i < 2; i++)
        {
            Assert.Empty(app.Services.GetRequiredService<KnownWays>().LegsOf("DLH77"));
            await WatchAsync(app, Hex, "DLH77", Fly(ToMadrid, North));
        }
        var flight = (await Open(app, 49.15, 3.8, "DLH77")).GetProperty("flight");
        Assert.Equal(("FRA", "MAD", "likely"), (flight.GetProperty("origin").GetProperty("iata").GetString(), flight.GetProperty("destination").GetProperty("iata").GetString(), flight.GetProperty("routeConfidence").GetString()));
        // One that the files know has nothing to add.
        await WatchAsync(app, Hex, "DLH1800", Fly(ToMadrid, North));
        Assert.Equal(1, app.Services.GetRequiredService<KnownWays>().Callsigns);
    }

    [Fact]
    public async Task A_flight_that_was_silent_for_a_while_is_still_one_flight()
    {
        using var app = App();
        var flight = Fly(ToMadrid, North, everyMinutes: 2);
        await WatchAsync(app, Hex, "DLH1800", flight[..^1]);
        Assert.Equal(1, Assert.Single(app.Services.GetRequiredService<KnownWays>().Of("EDDF", "LEMD")).Flights);
        // It had only been waiting to land.
        var store = app.Services.GetRequiredService<AircraftStore>();
        foreach (var (lat, lon, altitude) in new[] { (40.7, -3.4, (int?)4000), (40.47, -3.56, (int?)null) })
        {
            app.Clock.Pass(TimeSpan.FromMinutes(2));
            store.Apply([new Aircraft { Hex = Hex, Callsign = "DLH1800", Shape = "jet", Lat = lat, Lon = lon, Track = 210, Speed = 150, Altitude = altitude, OnGround = altitude is null, PositionAt = app.Clock.Ms }], app.Clock.Ms);
        }
        Assert.True(store.Find(Hex)!.Trail.Count > 3);
        await LearnerOf(app).StepAsync(Cancel);
        Assert.Equal(1, Assert.Single(app.Services.GetRequiredService<KnownWays>().Of("EDDF", "LEMD")).Flights);
    }

    [Fact]
    public async Task Nobody_is_learned_from_but_airlines_and_no_aircraft_is_on_disk()
    {
        using var app = App();
        for (var i = 0; i < 2; i++)
        {
            await WatchAsync(app, Hex, "DLH77", Fly(ToMadrid, North));
            await WatchAsync(app, "3cabcd", "DAIMA", Fly(ToMadrid, South));
            await WatchAsync(app, "3cabce", "GAF612", Fly(ToMadrid, South), military: true);
        }
        Assert.Single(app.Services.GetRequiredService<KnownWays>().Of("EDDF", "LEMD"));
        await LearnerOf(app).StopAsync(Cancel);
        using var file = new GZipStream(File.OpenRead(Path.Combine(app.DataDir, "ways.gz")), CompressionMode.Decompress);
        using var all = new MemoryStream();
        await file.CopyToAsync(all, Cancel);
        var text = Encoding.Latin1.GetString(all.ToArray());
        Assert.Contains("DLH77", text);
        foreach (var hidden in new[] { Hex, "3cabcd", "DAIMA", "D-AIMA", "GAF612" }) Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_flight_seen_in_the_middle_is_learned_from_when_opensky_saw_the_rest(bool asked)
    {
        using var app = App();
        var store = app.Services.GetRequiredService<AircraftStore>();
        store.KeepFinished = true;
        for (var i = 0; i < 2; i++)
        {
            app.Clock.Pass(TimeSpan.FromHours(20));
            var flight = Fly(ToMadrid, North, began: app.Clock.Ms);
            var half = flight.Count / 2;
            foreach (var point in flight[half..])
            {
                app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(point.At);
                store.Apply([new Aircraft { Hex = Hex, Callsign = "DLH1800", Shape = "jet", Lat = point.Lat, Lon = point.Lon, Altitude = point.Altitude, PositionAt = point.At }], point.At);
                if (asked && point.At == flight[half].At) store.Complete(Hex, "DLH1800", flight[..half]);
            }
            app.Clock.Pass(TimeSpan.FromMinutes(30));
            await LearnerOf(app).StepAsync(Cancel);
        }
        var ways = app.Services.GetRequiredService<KnownWays>().Of("EDDF", "LEMD");
        if (!asked) Assert.Empty(ways);
        else Assert.Equal(2, Assert.Single(ways).Flights);
    }

    // ---------------------------------------------------------------- with our own service

    private const string SwimUrl = "http://swim.example.com:8090";

    private static string Filed(string from, string to, IEnumerable<TrailPoint> trail) => JsonSerializer.Serialize(new
    {
        plan = new { status = "landed", origin = from, destination = to, departure = new { }, arrival = new { } },
        trail = trail.Select(point => new double?[] { point.At / 1000, point.Lat, point.Lon, point.Altitude }),
    });

    private static async Task LookOver(TestApp app, params string[] there)
    {
        app.Feed.Answer = request => Sky.Answer(app.Clock.Ms, aircraft: request.RequestUri!.Host == "swim.example.com" ? there : []);
        app.Clock.Pass(TimeSpan.FromMinutes(5));
        await LearnerOf(app).StepAsync(Cancel);
    }

    [Fact]
    public async Task Flights_that_our_own_service_saw_land_are_learned_from_it()
    {
        using var app = App(("Swim:Url", SwimUrl), ("Swim:Only", "false"));
        var leg = Leg("KATL", "KDEN");
        for (var i = 0; i < 2; i++)
        {
            var flight = Fly(leg, [(37, -92)], everyMinutes: 0.5, began: 1_798_800_000_000 + i * 86_400_000);
            app.Swim.Answer = request => request.RequestUri!.AbsolutePath == "/v1/flight/DAL12"
                ? FakeNet.Json(Filed("KATL", "KDEN", flight))
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            await LookOver(app, Sky.Plane("a00001", 37, -92, "DAL12"), Sky.Plane("a00002", 37, -93, "N123AB"));
            var asked = app.Swim.Asked.Count;
            await LookOver(app, Sky.Plane("a00001", 37, -95, "DAL12"), Sky.Plane("a00002", 37, -96, "N123AB"));
            // Nobody is asked about while they fly.
            Assert.Equal(asked, app.Swim.Asked.Count);
            await LookOver(app, Sky.Plane("a00001", leg.Destination.Lat, leg.Destination.Lon, "DAL12", "ground", 10), Sky.Plane("a00002", leg.Destination.Lat, leg.Destination.Lon, "N123AB", "ground", 10));
        }
        Assert.DoesNotContain(app.Swim.Urls, url => url.Contains("N123AB", StringComparison.Ordinal));
        var way = Assert.Single(app.Services.GetRequiredService<KnownWays>().Of("KATL", "KDEN"));
        Assert.Equal((2, 0f), (way.Flights, way.Unseen));
        Assert.InRange(way.Line.Length, 3, 20);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_flight_over_the_border_is_put_together_from_both_sides(bool outbound, bool bothSawTheBorder)
    {
        using var app = App(("Swim:Url", SwimUrl), ("Swim:Only", "false"));
        var leg = outbound ? Leg("KJFK", "EDDF") : Leg("EDDF", "KJFK");
        (double, double)[] over = outbound ? [(50, -50), (53, -20)] : [(53, -20), (50, -50)];
        for (var i = 0; i < 2; i++)
        {
            var whole = Fly(leg, over, began: app.Clock.Ms);
            var ours = whole.Where(point => point.Lon < -67).ToList();
            var theirs = whole.Where(point => point.Lon > (bothSawTheBorder ? -68.5 : -15)).ToList();
            var store = app.Services.GetRequiredService<AircraftStore>();
            app.Swim.Answer = request => request.RequestUri!.AbsolutePath == "/v1/flight/DLH401"
                ? FakeNet.Json(Filed(leg.Origin.Icao, leg.Destination.Icao, ours))
                : new HttpResponseMessage(HttpStatusCode.NotFound);

            async Task OurHalf()
            {
                app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(ours[^1].At);
                await LookOver(app, Sky.Plane("3c1111", ours[1].Lat, ours[1].Lon, "DLH401"));
                await LookOver(app);
            }
            async Task TheirHalf()
            {
                foreach (var point in theirs)
                {
                    app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(point.At);
                    store.Apply([new Aircraft { Hex = "3c1111", Callsign = "DLH401", Shape = "heavy", Lat = point.Lat, Lon = point.Lon, Speed = 450, Altitude = point.Altitude, PositionAt = point.At }], point.At, source: 1);
                }
                if (!outbound) return;
                app.Clock.Pass(TimeSpan.FromMinutes(16));
                await LearnerOf(app).StepAsync(Cancel);
            }
            store.KeepFinished = true;
            if (outbound)
            {
                await OurHalf();
                await TheirHalf();
            }
            else
            {
                await TheirHalf();
                await OurHalf();
            }
            app.Clock.Pass(TimeSpan.FromHours(20));
        }
        var way = Assert.Single(app.Services.GetRequiredService<KnownWays>().Of(leg.Origin.Icao, leg.Destination.Icao));
        Assert.Equal(2, way.Flights);
        if (bothSawTheBorder) Assert.InRange(way.Unseen, 0, 0.1);
        else Assert.InRange(way.Unseen, 0.5, 0.75);
    }
}
