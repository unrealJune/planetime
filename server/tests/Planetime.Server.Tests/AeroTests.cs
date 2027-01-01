using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Planetime.Server.Aero;
using Planetime.Server.Feeds;

namespace Planetime.Server.Tests;

/// <summary>Against answers written from FlightAware's OpenAPI document. Nothing here, or anywhere in these tests, asks the real one.</summary>
public sealed class AeroTests : IDisposable
{
    private const string Key = "test-key-that-must-never-be-logged";
    private readonly string _dir = Directory.CreateTempSubdirectory("planetime-aero-").FullName;
    private readonly FakeClock _clock = new();
    private readonly FakeNet _net = new() { Answer = Answer };
    private readonly LogLines _logs = new();
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Aircraft Aircraft = new() { Hex = "a44cfd", Callsign = "DAL2824", Registration = "N3764D", Shape = "jet", Lat = 39.2, Lon = -84.6, PositionAt = 0 };

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FlightPlans Plans(AeroOptions? options = null)
    {
        options ??= new AeroOptions { ApiKey = Key };
        var ledger = new AeroLedger(options, new ServerOptions { DataDir = _dir }, _clock, new Logger<AeroLedger>(_logs));
        return new FlightPlans(options, new AeroApi(options, ledger, new FakeClients(_net), new Logger<AeroApi>(_logs)), _clock);
    }

    private sealed class Logger<T>(LogLines lines) : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) => lines.Log(level, id, state, error, format);
    }

    private static object Flight(string id, string registration, string? off, string? on, string from = "KMCO", string to = "KCVG", bool cancelled = false) => new
    {
        ident = "DAL2824", ident_icao = "DAL2824", ident_iata = "DL2824", fa_flight_id = id, registration, cancelled, blocked = false, diverted = false, position_only = false,
        origin = new { code = from, code_icao = from, code_iata = from[1..], code_lid = from[1..], timezone = "America/New_York", name = from, city = from, airport_info_url = "/airports/" + from },
        destination = new { code = to, code_icao = to, code_iata = to[1..], code_lid = to[1..], timezone = "America/New_York", name = to, city = to, airport_info_url = "/airports/" + to },
        departure_delay = 300, arrival_delay = -60, filed_ete = 7200, progress_percent = 97, status = "En Route / On Time", aircraft_type = "B738", route_distance = 757, filed_airspeed = 450,
        filed_altitude = 360, route = "JEEMY3 BUGGZ DCT", codeshares = new[] { "AFR2345" }, codeshares_iata = new[] { "AF2345" },
        scheduled_out = "2027-01-01T16:20:00Z", estimated_out = "2027-01-01T16:25:00Z", actual_out = off is null ? null : "2027-01-01T16:25:00Z",
        scheduled_off = "2027-01-01T16:30:00Z", estimated_off = "2027-01-01T16:40:00Z", actual_off = off, scheduled_on = "2027-01-01T18:40:00Z", estimated_on = "2027-01-01T18:46:00Z", actual_on = on,
        scheduled_in = "2027-01-01T18:50:00Z", estimated_in = "2027-01-01T18:55:00Z", actual_in = (string?)null,
        gate_origin = "73", gate_destination = "B12", terminal_origin = "B", terminal_destination = "3", baggage_claim = "4", type = "Airline",
    };

    private static HttpResponseMessage Flights(params object[] flights) => FakeNet.Json(JsonSerializer.Serialize(new { links = (object?)null, num_pages = 1, flights }));

    private static HttpResponseMessage Answer(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith("/track", StringComparison.Ordinal)
        ? FakeNet.Json("""
            {"actual_distance":640,"positions":[
            {"fa_flight_id":"now","altitude":2,"altitude_change":"C","groundspeed":160,"heading":180,"latitude":28.43,"longitude":-81.31,"timestamp":"2027-01-01T16:40:30Z","update_type":"A"},
            {"fa_flight_id":"now","altitude":360,"altitude_change":"-","groundspeed":450,"heading":340,"latitude":33.1,"longitude":-82.9,"timestamp":"2027-01-01T17:30:00Z","update_type":"A"}]}
            """)
        : Flights(
            Flight("tomorrow", "N1", null, null),
            Flight("other-airframe", "N999ZZ", "2027-01-01T17:00:00Z", null, "KCVG", "KMCO"),
            Flight("now", "N3764D", "2027-01-01T16:40:00Z", null),
            Flight("yesterday", "N3764D", "2026-12-31T16:40:00Z", "2026-12-31T18:40:00Z"));

    [Fact]
    public async Task The_plan_is_of_the_flight_this_airframe_is_making_now()
    {
        var filed = await Plans().FindAsync("DAL2824", Aircraft, Cancel);
        Assert.Equal(("KMCO", "KCVG"), (filed!.Origin, filed.Destination));
        Assert.Equal("En Route / On Time", filed.Plan.Status);
        Assert.Equal(36_000, filed.Plan.FiledAltitude);
        Assert.Equal(["AF2345"], filed.Plan.Codeshares);
        Assert.Equal(new PlanStop(Ms("16:20"), Ms("16:25"), Ms("16:25"), "B", "73", null), filed.Plan.Departure);
        Assert.Equal(new PlanStop(Ms("18:50"), Ms("18:55"), null, "3", "B12", "4"), filed.Plan.Arrival);
        Assert.Equal([new TrailPoint(-81.31, 28.43, 200, Ms("16:40") + 30_000), new TrailPoint(-82.9, 33.1, 36_000, Ms("17:30"))], filed.Track);

        Assert.Equal(
            ["https://aeroapi.flightaware.com/aeroapi/flights/DAL2824?ident_type=designator&max_pages=1", "https://aeroapi.flightaware.com/aeroapi/flights/now/track"],
            _net.Urls);
        Assert.All(_net.Asked, request => Assert.Equal(Key, Assert.Single(request.Headers.GetValues("x-apikey"))));
    }

    private static long Ms(string time) => DateTimeOffset.Parse($"2027-01-01T{time}:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [Fact]
    public async Task An_open_sheet_pays_for_its_plan_every_five_minutes_and_its_track_once()
    {
        var plans = Plans();
        for (var i = 0; i < 10; i++)
        {
            await plans.FindAsync("DAL2824", Aircraft, Cancel);
            _clock.Pass(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(2, _net.Urls.Count(url => url.Contains("max_pages")));
        Assert.Single(_net.Urls, url => url.EndsWith("/track"));
    }

    [Fact]
    public async Task Twenty_people_opening_one_flight_pay_once()
    {
        var plans = Plans();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => plans.FindAsync("DAL2824", Aircraft, Cancel)));
        Assert.Equal(2, _net.Asked.Count);
    }

    [Fact]
    public async Task The_month_ends_at_its_budget_and_a_restart_does_not_forget()
    {
        // Room for one plan with its track (0.017), and one more plan (0.005), but not its track.
        var options = new AeroOptions { ApiKey = Key, MonthlyBudgetUsd = 0.025m };
        var plans = Plans(options);
        Assert.NotEmpty((await plans.FindAsync("DAL2824", Aircraft, Cancel))!.Track);
        _clock.Pass(TimeSpan.FromMinutes(6));
        await plans.FindAsync("DAL2824", Aircraft, Cancel);
        Assert.Equal(3, _net.Asked.Count);

        _clock.Pass(TimeSpan.FromMinutes(6));
        Assert.Null(await plans.FindAsync("DAL2824", Aircraft, Cancel));
        Assert.Null(await Plans(options).FindAsync("DAL2824", Aircraft, Cancel));
        Assert.Equal(3, _net.Asked.Count);

        _clock.Now = new DateTimeOffset(2027, 2, 1, 0, 0, 1, TimeSpan.Zero);
        Assert.NotNull(await Plans(options).FindAsync("DAL2824", Aircraft, Cancel));
    }

    [Fact]
    public async Task A_ledger_that_cannot_be_read_stops_all_spending()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "aeroapi"));
        File.WriteAllText(Path.Combine(_dir, "aeroapi", "ledger.json"), "{ half a fi");
        Assert.Null(await Plans().FindAsync("DAL2824", Aircraft, Cancel));
        Assert.Empty(_net.Asked);
    }

    [Fact]
    public async Task No_more_than_ten_result_sets_a_minute()
    {
        var plans = Plans();
        _net.Answer = _ => Flights();
        for (var i = 0; i < 15; i++) await plans.FindAsync($"DAL{i + 1}", Aircraft, Cancel);
        Assert.Equal(10, _net.Asked.Count);
        _clock.Pass(61);
        await plans.FindAsync("DAL99", Aircraft, Cancel);
        Assert.Equal(11, _net.Asked.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{}")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.InternalServerError, "oops")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, """{"flights":[]}""")]
    [InlineData(HttpStatusCode.OK, "{}")]
    public async Task Any_failure_is_just_no_plan_and_is_not_paid_for_again_at_once(HttpStatusCode status, string body)
    {
        _net.Answer = _ => FakeNet.Json(body, status);
        var plans = Plans();
        Assert.Null(await plans.FindAsync("DAL2824", Aircraft, Cancel));
        _clock.Pass(TimeSpan.FromMinutes(10));
        Assert.Null(await plans.FindAsync("DAL2824", Aircraft, Cancel));
        Assert.Single(_net.Asked);
        Assert.DoesNotContain(Key, _logs.Text);
    }

    [Fact]
    public async Task A_plan_without_its_track_is_still_a_plan()
    {
        _net.Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/track", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Answer(request);
        var filed = await Plans().FindAsync("DAL2824", Aircraft, Cancel);
        Assert.Empty(filed!.Track);
        Assert.Equal("KCVG", filed.Destination);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_asked()
    {
        Assert.Null(await Plans(new AeroOptions()).FindAsync("DAL2824", Aircraft, Cancel));
        Assert.Empty(_net.Asked);
    }

    [Fact]
    public async Task What_FlightAware_says_never_reaches_the_disk()
    {
        await Plans().FindAsync("DAL2824", Aircraft, Cancel);
        Assert.Equal("ledger.json", Path.GetFileName(Assert.Single(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))));
    }
}
