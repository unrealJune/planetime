using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Planetime.Server.Feeds;
using Planetime.Server.Geo;
using Planetime.Server.Reference;
using Planetime.Server.Ways;

namespace Planetime.Server.Tests;

/// <summary>Where airliners fly, whatever they come from and go to.</summary>
public sealed class CorridorTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private const long Began = 1_798_800_000_000;

    /// <summary>East over Germany, and at the corner down along the Danube.</summary>
    private static readonly Spot[] Bend = [new(50, 6), new(50, 11), new(48.8f, 17)];
    private static readonly Airport Budapest = FeedRig.Airports.Find("LHBP")!, Warsaw = FeedRig.Airports.Find("EPWA")!;

    private readonly string _dir = Directory.CreateTempSubdirectory("planetime-corridors-").FullName;
    private readonly FakeClock _clock = new();
    private readonly Corridors _corridors;

    public CorridorTests() => _corridors = new Corridors(_clock);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>At 480 knots along a line, seen every so often.</summary>
    private static List<TrailPoint> Fly(Spot[] line, double everyMinutes = 1, double asideNm = 0, int? altitude = 35_000, long began = Began)
    {
        List<TrailPoint> trail = [];
        for (var at = 0.0; at < Lines.Length(line); at += everyMinutes * 8)
        {
            var (lat, lon, course) = Lines.Onward(line, 0, 0, at);
            (lat, lon) = Sphere.Ahead(lat, lon, course + 90, asideNm);
            trail.Add(new TrailPoint(lon, lat, altitude, began + (long)(at / 8 * 60_000)));
        }
        return trail;
    }

    private void Learn(Spot[] line, int flights = 4)
    {
        for (var i = 0; i < flights; i++) _corridors.Learn(Fly(line, asideNm: i * 0.5));
    }

    private static double Aside(Spot[] line, double lat, double lon) => Lines.Nearest(line, lat, lon).AsideNm;

    [Fact]
    public void A_flight_goes_round_the_corner_where_others_did()
    {
        Learn(Bend);
        var (lat, lon) = (50, 7);
        var followed = _corridors.Ahead(lat, lon, 90, null, 350)!;
        foreach (var distance in new[] { 50, 150, 200, 300 })
        {
            var there = followed.After(distance);
            Assert.InRange(Aside(Bend, there.Lat, there.Lon), 0, 5);
        }
        Assert.InRange(followed.After(300).Course, 100, 112);
        // Nobody has come the other way, or from anywhere else.
        Assert.Null(_corridors.Ahead(lat, lon, 270, null, 50));
        Assert.Null(_corridors.Ahead(40, 30, 90, null, 350));
    }

    [Fact]
    public void One_flight_is_not_a_corridor()
    {
        Learn(Bend, flights: 1);
        Assert.Null(_corridors.Ahead(50, 7, 90, null, 350));
        Learn(Bend, flights: 1);
        Assert.NotNull(_corridors.Ahead(50, 7, 90, null, 350));
    }

    [Fact]
    public void Where_corridors_part_it_takes_the_one_that_leads_there()
    {
        Spot[] on = [new(50, 6), new(50, 11), new(50.6f, 19)];
        Learn(Bend, flights: 4);
        Learn(on, flights: 3);
        var (budapest, warsaw) = (_corridors.To(50, 7, 90, Budapest)!, _corridors.To(50, 7, 90, Warsaw)!);
        Assert.InRange(Aside(Bend, budapest.After(250).Lat, budapest.After(250).Lon), 0, 6);
        Assert.InRange(Aside(on, warsaw.After(250).Lat, warsaw.After(250).Lon), 0, 6);
        foreach (var (way, to) in new[] { (budapest, Budapest), (warsaw, Warsaw) })
        {
            var end = way.Draw()[^1];
            Assert.Equal((Math.Round(to.Lon, 3), Math.Round(to.Lat, 3)), (Math.Round(end[0], 3), Math.Round(end[1], 3)));
            Assert.InRange(way.RemainingNm, Sphere.Distance(50, 7, to.Lat, to.Lon), Sphere.Distance(50, 7, to.Lat, to.Lon) * 1.3);
        }
    }

    [Fact]
    public void Where_hardly_anybody_was_seen_the_shortest_way_is_as_good()
    {
        Learn([new(50, 6), new(50, 7.5f)]);
        Assert.Null(_corridors.To(50, 6.1, 90, FeedRig.Airports.Find("OMDB")!));
        // And close to the airport there is nothing left to follow.
        Assert.Null(_corridors.To(50, 7.4, 90, FeedRig.Airports.Find("EDDF")!));
    }

    [Fact]
    public void Only_what_was_seen_up_there_is_learned()
    {
        // Nine minutes between two reports, and it may have been anywhere. Low, it turns for a runway.
        _corridors.Learn(Fly(Bend, everyMinutes: 9));
        _corridors.Learn(Fly(Bend, altitude: 5_000));
        _corridors.Learn(Fly(Bend, altitude: null));
        _corridors.Learn([]);
        Assert.Equal(0, _corridors.Count);
    }

    [Fact]
    public void One_that_circles_has_passed_once()
    {
        List<TrailPoint> rounds = [.. Enumerable.Range(0, 200).Select(i =>
        {
            var (lat, lon) = Sphere.Ahead(50, 8, i * 18, 12);
            return new TrailPoint(lon, lat, 20_000, Began + i * 30_000);
        })];
        _corridors.Learn(rounds);
        Assert.InRange(_corridors.Count, 5, 60);
        Assert.All(_corridors.All, knot => Assert.Equal(1, knot.Flights));
    }

    [Fact]
    public void What_nobody_flies_any_more_is_forgotten()
    {
        Learn(Bend, flights: 4);
        Learn([new(40, 20), new(42, 25)], flights: 1);
        _clock.Pass(TimeSpan.FromDays(7));
        _corridors.Tidy();
        Assert.NotNull(_corridors.Ahead(50, 7, 90, null, 350));
        Assert.DoesNotContain(_corridors.All, knot => knot.Lat < 44);
        _clock.Pass(TimeSpan.FromDays(150));
        _corridors.Tidy();
        Assert.Equal(0, _corridors.Count);
    }

    [Fact]
    public void There_are_never_too_many_and_the_busiest_stay()
    {
        var day = (int)(_clock.Ms / 86_400_000);
        _corridors.Restore(Enumerable.Range(0, Corridors.Most + 1000).Select(i => new Knot(-60 + i / 600 * 0.2f, -180 + i % 600 * 0.6f, 90, i % 100 == 0 ? 9 : 1, day)));
        Assert.True(_corridors.Count > Corridors.Most);
        _corridors.Tidy();
        Assert.InRange(_corridors.Count, Corridors.Most * 0.85, Corridors.Most);
        Assert.Equal(Corridors.Most / 100 + 10, _corridors.Busy(5).Count());
    }

    [Fact]
    public void It_survives_a_restart_in_little_space()
    {
        var file = new CorridorsFile(new ServerOptions { DataDir = _dir }, NullLogger<CorridorsFile>.Instance);
        Learn(Bend, flights: 3);
        _clock.Pass(TimeSpan.FromDays(3));
        Learn([new(20, 178), new(22, -177)], flights: 2);
        file.Save(_corridors);
        Assert.InRange(new FileInfo(Path.Combine(_dir, "corridors.gz")).Length, 50, _corridors.Count * 9);

        var again = new Corridors(_clock);
        file.Load(again);
        Assert.Equal(_corridors.Count, again.Count);
        foreach (var (mine, theirs) in _corridors.All.OrderBy(knot => knot.Lon).Zip(again.All.OrderBy(knot => knot.Lon)))
        {
            Assert.InRange(Sphere.Distance(mine.Lat, mine.Lon, theirs.Lat, theirs.Lon), 0, 0.05);
            Assert.InRange(Sphere.Turn(mine.Course, theirs.Course), 0, 0.8);
            Assert.Equal(mine.Flights, theirs.Flights, 0.13);
            Assert.Equal(mine.Day, theirs.Day);
        }
    }

    [Fact]
    public void A_broken_file_costs_what_was_learned_and_nothing_else()
    {
        var file = new CorridorsFile(new ServerOptions { DataDir = _dir }, NullLogger<CorridorsFile>.Instance);
        var path = Path.Combine(_dir, "corridors.gz");
        file.Load(_corridors);
        Learn(Bend);
        file.Save(_corridors);
        var good = File.ReadAllBytes(path);
        static byte[] Packed(params byte[] content)
        {
            using var to = new MemoryStream();
            using (var gzip = new GZipStream(to, CompressionLevel.Fastest)) gzip.Write(content);
            return to.ToArray();
        }
        foreach (var bad in new[] { [], good[..(good.Length / 2)], [1, 2, 3], Packed(1, 0, 0, 0), Packed(2, 0, 0, 0, 0, 0, 0, 0, 0), Packed(1, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255, 7), Packed(1, 0, 0, 0, 0, 0, 0, 0, 1, 255, 255, 255, 127, 0, 0, 4, 0), Packed(1, 0, 0, 0, 0, 0, 0, 0, 1, 2, 2, 0, 0, 0) })
        {
            File.WriteAllBytes(path, bad);
            var empty = new Corridors(_clock);
            file.Load(empty);
            Assert.Equal(0, empty.Count);
        }
    }

    [Fact]
    public void Estimates_follow_the_corridor()
    {
        Learn(Bend);
        var jet = new Aircraft { Hex = "3c4b26", Shape = "jet", Lat = 50, Lon = 7, Track = 90, Speed = 480, Altitude = 36_000, VerticalRate = 0, PositionAt = _clock.Ms };
        var estimates = new Estimates(new Borders([]), corridors: _corridors);
        var way = estimates.WayOf(jet)!;
        Assert.Null(way.Destination);
        var there = estimates.At(jet, 0, way, _clock.Ms + 30 * 60_000)!;
        Assert.InRange(Aside(Bend, there.Lat, there.Lon), 0, 5);
        Assert.InRange(there.Track!.Value, 100, 112);
        // Without one it would have gone straight on.
        var straight = new Estimates(new Borders([])).At(jet, 0, Way.Unknown, _clock.Ms + 30 * 60_000)!;
        Assert.InRange(Aside(Bend, straight.Lat, straight.Lon), 12, 200);
    }

    // ---------------------------------------------------------------- as lines

    [Fact]
    public void A_corridor_is_one_line_that_says_how_busy_it_is()
    {
        Learn(Bend, flights: 12);
        Learn([new(40, 20), new(42, 25)], flights: 3);
        Learn([new(30, 20), new(32, 25)], flights: 2);
        var lanes = CorridorLines.Draw(_corridors);
        var (busy, quiet) = (lanes.Where(lane => lane.Box.South > 44).ToList(), lanes.Where(lane => lane.Box.South < 44).ToList());
        Assert.Equal(1, busy.Max(lane => lane.Strength));
        Assert.InRange(busy.Sum(lane => Lines.Length(lane.Line)), Lines.Length(Bend) * 0.9, Lines.Length(Bend) * 1.1);
        Assert.All(busy.SelectMany(lane => lane.Line), spot => Assert.InRange(Aside(Bend, spot.Lat, spot.Lon), 0, 5));
        // In the direction of flight.
        Assert.True(busy[0].Line[0].Lon < busy[0].Line[^1].Lon);
        Assert.All(quiet, lane => Assert.InRange(lane.Strength, 0.01, 0.7));
        // Two can be a coincidence.
        Assert.DoesNotContain(lanes, lane => lane.Box.South < 35);
    }

    [Fact]
    public void A_line_ends_at_the_date_line_and_goes_on_behind_it()
    {
        Learn([new(20, 177), new(22, -177)], flights: 4);
        var map = new CorridorMap(_corridors, _clock);
        Assert.All(map.In(new Bbox(-180, -90, 180, 90)).Lanes, lane => Assert.InRange(lane.Box.East - lane.Box.West, 0, 4));
        Assert.Contains(map.In(new Bbox(170, 0, 179, 40)).Lanes, lane => lane.Box.East > 179);
        Assert.Equal(map.In(new Bbox(-180, -90, 180, 90)).Lanes.Count, map.In(new Bbox(170, 0, -170, 40)).Lanes.Count);
        Assert.Empty(map.In(new Bbox(0, 0, 40, 40)).Lanes);
        Assert.Empty(map.In(new Bbox(170, 30, -170, 40)).Lanes);
    }

    [Fact]
    public async Task Somebody_who_looks_later_sees_more()
    {
        var map = new CorridorMap(_corridors, _clock);
        var world = new Bbox(-180, -90, 180, 90);
        Assert.Empty(map.In(world).Lanes);
        Learn(Bend, flights: 4);
        // Nobody has to wait for the new lines.
        map.In(world);
        await FeedRig.Until(() => map.In(world).Lanes.Count > 0);
        var before = map.In(world).Lanes.Count;
        Learn([new(40, 20), new(42, 25)], flights: 4);
        Assert.Equal(before, map.In(world).Lanes.Count);
        _clock.Pass(TimeSpan.FromMinutes(16));
        await FeedRig.Until(() => map.In(world).Lanes.Count > before);
    }

    // ---------------------------------------------------------------- in a running server

    private static TestApp App(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string> { ["Routes:Learn"] = "true" };
        foreach (var (key, value) in more) settings[key] = value;
        var app = new TestApp(settings: settings);
        app.Routes.Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/DLH-all.csv", StringComparison.Ordinal)
            ? FakeNet.Csv("Callsign,Code,Number,AirlineCode,AirportCodes\nDLH5,DLH,5,DLH,EDDF-LHBP\n")
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        return app;
    }

    private static Corridors CorridorsOf(TestApp app) => app.Services.GetRequiredService<Corridors>();
    private static Learner LearnerOf(TestApp app) => app.Services.GetServices<IHostedService>().OfType<Learner>().Single();

    /// <summary>A flight goes by and lands somewhere that nobody knows.</summary>
    private static async Task WatchAsync(TestApp app, string hex, string callsign, bool military = false)
    {
        var store = app.Services.GetRequiredService<AircraftStore>();
        store.KeepFinished = true;
        app.Clock.Pass(TimeSpan.FromHours(20));
        var flight = Fly(Bend, everyMinutes: 3, began: app.Clock.Ms);
        foreach (var point in flight.Append(new TrailPoint(flight[^1].Lon, flight[^1].Lat, 3_000, flight[^1].At + 60_000)))
        {
            app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(point.At);
            store.Apply([new Aircraft { Hex = hex, Callsign = callsign, Registration = "D-AIMA", Shape = "jet", Lat = point.Lat, Lon = point.Lon, Track = 90, Speed = 480, Altitude = point.Altitude, PositionAt = point.At, Military = military }], point.At);
        }
        app.Clock.Pass(TimeSpan.FromMinutes(16));
        await LearnerOf(app).StepAsync(Cancel);
        await LearnerOf(app).StepAsync(Cancel);
    }

    [Fact]
    public async Task A_flight_between_airports_that_nobody_was_seen_between_follows_the_others()
    {
        using var app = App();
        for (var i = 0; i < 3; i++) await WatchAsync(app, "3c4b26", $"AUA{i}");
        Assert.Equal(0, app.Services.GetRequiredService<KnownWays>().Pairs);

        app.Feed.Answer = _ => Sky.Answer(app.Clock.Ms, aircraft: [Sky.Plane("3c9999", 50, 7.5, "DLH5", track: 90)]);
        var client = app.Client();
        (await client.GetAsync("/api/v1/aircraft?bbox=7,49,8,51", Cancel)).EnsureSuccessStatusCode();
        var detail = await client.GetFromJsonAsync<JsonElement>("/api/v1/aircraft/3c9999", Cancel);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("usual").ValueKind);
        Spot[] line = [.. detail.GetProperty("corridor").EnumerateArray().Select(place => new Spot(place[1].GetSingle(), place[0].GetSingle()))];
        Assert.InRange(Aside(line, 50, 11), 0, 10);
        Assert.InRange(Lines.Distance(line[^1], new((float)Budapest.Lat, (float)Budapest.Lon)), 0, 0.1);
        var (straight, progress) = (Sphere.Distance(50, 7.5, Budapest.Lat, Budapest.Lon), detail.GetProperty("progress"));
        Assert.InRange(progress.GetProperty("remainingNm").GetDouble(), straight + 2, straight * 1.2);
        Assert.InRange(progress.GetProperty("flownNm").GetDouble(), 30, 60);

        var info = await client.GetFromJsonAsync<JsonElement>("/api/v1/info", Cancel);
        Assert.True(info.GetProperty("features").GetProperty("corridors").GetBoolean());
        var answer = await client.GetAsync("/api/v1/corridors?bbox=0,40,20,55", Cancel);
        Assert.Equal((true, TimeSpan.FromMinutes(5)), (answer.Headers.CacheControl!.Private, answer.Headers.CacheControl.MaxAge!.Value));
        var map = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Cancel)).RootElement;
        Assert.Equal(("FeatureCollection", false), (map.GetProperty("type").GetString(), map.GetProperty("truncated").GetBoolean()));
        var feature = map.GetProperty("features")[0];
        Assert.Equal("MultiLineString", feature.GetProperty("geometry").GetProperty("type").GetString());
        Assert.All(feature.GetProperty("geometry").GetProperty("coordinates").EnumerateArray(), line => Assert.True(line.GetArrayLength() > 1));
        var strengths = map.GetProperty("features").EnumerateArray().Select(one => one.GetProperty("properties").GetProperty("strength").GetDouble()).ToList();
        Assert.Equal(strengths.Distinct().Order(), strengths);
        Assert.InRange(feature.GetProperty("properties").GetProperty("strength").GetDouble(), 0.05, 1);
        Assert.Equal(["type", "properties", "geometry"], feature.EnumerateObject().Select(part => part.Name));
        Assert.Equal(["strength"], feature.GetProperty("properties").EnumerateObject().Select(part => part.Name));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/corridors", Cancel)).StatusCode);
    }

    [Fact]
    public async Task Only_airlines_are_learned_from_and_nobody_is_on_disk()
    {
        using var app = App();
        await WatchAsync(app, "3cabcd", "DAIMA");
        await WatchAsync(app, "3cabce", "GAF612", military: true);
        Assert.Equal(0, CorridorsOf(app).Count);
        await WatchAsync(app, "3c4b26", "AUA77");
        Assert.NotEqual(0, CorridorsOf(app).Count);
        await LearnerOf(app).StopAsync(Cancel);
        using var file = new GZipStream(File.OpenRead(Path.Combine(app.DataDir, "corridors.gz")), CompressionMode.Decompress);
        using var all = new MemoryStream();
        await file.CopyToAsync(all, Cancel);
        // Places, directions and counts are all there is room for.
        Assert.InRange(all.Length, CorridorsOf(app).Count * 5, CorridorsOf(app).Count * 9 + 12);
        var text = Encoding.Latin1.GetString(all.ToArray());
        foreach (var hidden in new[] { "3c4b26", "AUA77", "D-AIMA", "AUA", "LHBP" }) Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task What_opensky_saw_of_a_flight_counts_too()
    {
        using var app = App();
        var store = app.Services.GetRequiredService<AircraftStore>();
        store.KeepFinished = true;
        var flight = Fly(Bend, everyMinutes: 3, began: app.Clock.Ms);
        var half = flight.Count / 2;
        foreach (var point in flight[half..].Append(new TrailPoint(flight[^1].Lon, flight[^1].Lat, 3_000, flight[^1].At + 60_000)))
        {
            app.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(point.At);
            store.Apply([new Aircraft { Hex = "3c4b26", Callsign = "AUA77", Shape = "jet", Lat = point.Lat, Lon = point.Lon, Track = 90, Speed = 480, Altitude = point.Altitude, PositionAt = point.At }], point.At);
            if (point.At == flight[half].At) store.Complete("3c4b26", "AUA77", flight[..half]);
        }
        app.Clock.Pass(TimeSpan.FromMinutes(16));
        await LearnerOf(app).StepAsync(Cancel);
        // Also where only they saw it.
        Assert.Contains(CorridorsOf(app).All, knot => knot.Lon < flight[half / 2].Lon);
        Assert.Contains(CorridorsOf(app).All, knot => knot.Lon > flight[half].Lon + 1);
        Assert.All(CorridorsOf(app).All, knot => Assert.InRange(knot.Flights, 0.9, 1));
    }

    [Fact]
    public async Task A_flight_that_comes_twice_has_passed_once()
    {
        using var app = App();
        await WatchAsync(app, "3c4b26", "AUA77");
        var (count, changes) = (CorridorsOf(app).Count, CorridorsOf(app).All.Max(knot => knot.Flights));
        var store = app.Services.GetRequiredService<AircraftStore>();
        // It had only been waiting to land.
        foreach (var altitude in new int?[] { 2_500, null })
        {
            app.Clock.Pass(TimeSpan.FromMinutes(2));
            store.Apply([new Aircraft { Hex = "3c4b26", Callsign = "AUA77", Shape = "jet", Lat = 48.7, Lon = 17.2, Track = 90, Speed = 150, Altitude = altitude, OnGround = altitude is null, PositionAt = app.Clock.Ms }], app.Clock.Ms);
        }
        await LearnerOf(app).StepAsync(Cancel);
        Assert.Equal((count, changes), (CorridorsOf(app).Count, CorridorsOf(app).All.Max(knot => knot.Flights)));
    }

    [Fact]
    public async Task What_our_own_service_saw_counts_even_when_nobody_knows_the_airports()
    {
        using var app = App(("Swim:Url", "http://swim.example.com:8090"), ("Swim:Only", "false"));
        var flight = Fly([new(37, -100), new(38, -92)], everyMinutes: 0.5, began: app.Clock.Ms);
        app.Swim.Answer = request => request.RequestUri!.AbsolutePath == "/v1/flight/DAL12"
            ? FakeNet.Json(JsonSerializer.Serialize(new
            {
                plan = new { status = "landed", origin = "XX01", destination = "XX02", departure = new { }, arrival = new { } },
                trail = flight.Select(point => new double?[] { point.At / 1000, point.Lat, point.Lon, point.Altitude }),
            }))
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        foreach (var there in new[] { [Sky.Plane("a00001", 37, -98, "DAL12")], Array.Empty<string>() })
        {
            app.Feed.Answer = request => Sky.Answer(app.Clock.Ms, aircraft: request.RequestUri!.Host == "swim.example.com" ? there : []);
            app.Clock.Pass(TimeSpan.FromMinutes(5));
            await LearnerOf(app).StepAsync(Cancel);
        }
        Assert.InRange(CorridorsOf(app).Count, 30, 120);
        Assert.Equal(0, app.Services.GetRequiredService<KnownWays>().Pairs);
    }
}
