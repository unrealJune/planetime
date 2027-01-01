using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Planetime.Server.Feeds;
using Planetime.Server.Flights;
using Planetime.Server.Reference;

namespace Planetime.Server.Tests;

public sealed class FlightNumberTests
{
    private static readonly Airlines Airlines = new();

    [Theory]
    [InlineData("DAL2824", "DL2824")]
    [InlineData("DAL12P", "DL12P")]
    [InlineData("AAL0012", "AA12")]
    [InlineData("EDV5021", "9E5021")]
    [InlineData("JBU1", "B61")]
    // Chosen so as not to sound like the flight number, so there is none to be had from it.
    [InlineData("RYR7VK", "RYR7VK")]
    [InlineData("BAW9CK", "BAW9CK")]
    public void A_callsign_becomes_the_number_on_the_ticket(string callsign, string number) =>
        Assert.Equal(number, FlightNumbers.Read(callsign, Airlines)?.Number);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("N3764D")]
    [InlineData("N12345")]
    [InlineData("REACH31")]
    [InlineData("ZZZ123")]
    [InlineData("DAL")]
    public void Anyone_else_has_no_flight_number(string? callsign) => Assert.Null(FlightNumbers.Read(callsign, Airlines));

    [Theory]
    [InlineData("DL2824")]
    [InlineData("dl 2824")]
    [InlineData("DL-2824")]
    [InlineData("DAL2824")]
    [InlineData("delta 2824")]
    [InlineData("Delta Air Lines 2824")]
    public void A_flight_may_be_typed_in_many_ways(string typed) => Assert.Equal("DAL2824", FlightNumbers.Callsigns(typed, Airlines)[0]);

    [Theory]
    [InlineData("9E5021", "EDV5021")]
    [InlineData("B6 1", "JBU1")]
    [InlineData("DL0012", "DAL12")]
    public void Codes_may_hold_digits_and_numbers_leading_zeros(string typed, string callsign) => Assert.Contains(callsign, FlightNumbers.Callsigns(typed, Airlines));

    [Theory]
    [InlineData("CVG")]
    [InlineData("Cincinnati")]
    [InlineData("a44cfd")]
    [InlineData("N3764D")]
    public void Other_things_are_not_flights(string typed) => Assert.DoesNotContain("DAL", string.Join(",", FlightNumbers.Callsigns(typed, Airlines)));
}

public sealed class LegTests
{
    private static readonly Airports Airports = new();
    private static readonly List<Airport> Day = [.. new[] { "KCVG", "KMCO", "KCVG" }.Select(code => Airports.Find(code)!)];

    private static Aircraft At(double lat, double lon, int? altitude, int? speed, double? track, int? rate) => new()
    {
        Hex = "a44cfd", Callsign = "DAL2824", Shape = "jet", Lat = lat, Lon = lon, Altitude = altitude, Speed = speed, Track = track, VerticalRate = rate, PositionAt = 0,
    };

    private static (string Leg, bool Likely)? Choose(IReadOnlyList<Airport> route, Aircraft aircraft) =>
        Legs.Choose(route, aircraft) is var (leg, likely) ? ($"{leg.Origin.Iata}-{leg.Destination.Iata}", likely) : null;

    /// <summary>Seen on 2027-01-01: flying away from Cincinnati's airport at 2,725 ft, and about to land there.</summary>
    [Fact]
    public void An_arrival_on_its_way_round_to_the_runway_is_an_arrival() =>
        Assert.Equal(("MCO-CVG", true), Choose(Day, At(39.2234, -84.6012, 2725, 169, 231.04, -704)));

    [Fact]
    public void The_same_place_climbing_is_a_departure() =>
        Assert.Equal(("CVG-MCO", true), Choose(Day, At(39.2234, -84.6012, 4725, 240, 130, 2200)));

    [Theory]
    [InlineData(165, "CVG-MCO")]
    [InlineData(345, "MCO-CVG")]
    public void On_the_way_the_heading_decides(double track, string leg) => Assert.Equal((leg, true), Choose(Day, At(34, -83, 36000, 450, track, 0)));

    [Fact]
    public void Without_a_heading_or_a_climb_it_is_a_guess()
    {
        Assert.Equal(false, Choose(Day, At(34, -83, 36000, null, null, null))?.Likely);
        // Going across, over the middle of the leg.
        Assert.Equal(false, Choose(Day, At(34, -83, 36000, 450, 255, 0))?.Likely);
    }

    [Fact]
    public void An_aircraft_on_another_continent_is_not_flying_this_route()
    {
        Assert.Null(Choose(Day, At(51.5, -0.5, 36000, 450, 90, 0)));
        Assert.Null(Choose([.. Day.Take(1)], At(39, -84, 36000, 450, 90, 0)));
    }

    [Fact]
    public void A_long_leg_may_bend_with_the_wind()
    {
        List<Airport> atlantic = [Airports.Find("KJFK")!, Airports.Find("EGLL")!];
        // 180 nm south of the great circle, on a track for the jet stream.
        Assert.Equal(("JFK-LHR", true), Choose(atlantic, At(50, -35, 37000, 560, 75, 0)));
    }

    [Fact]
    public void A_triangle_has_three_legs()
    {
        List<Airport> route = [.. new[] { "KATL", "KMEM", "KDFW" }.Select(code => Airports.Find(code)!)];
        Assert.Equal(("ATL-MEM", true), Choose(route, At(34.4, -87.2, 34000, 420, 285, 0)));
        Assert.Equal(("MEM-DFW", true), Choose(route, At(34, -93.5, 34000, 420, 245, 0)));
    }
}

public sealed class RoutesTests
{
    public const string Delta2824 = """
        {"callsign":"DAL2824","number":"2824","airline_code":"DAL","airport_codes":"KCVG-KMCO-KCVG","_airport_codes_iata":"CVG-MCO-CVG","_airports":[
        {"name":"Cincinnati Northern Kentucky International Airport","icao":"KCVG","iata":"CVG","location":"Cincinnati / Covington","countryiso2":"US","lat":39.048801,"lon":-84.667801,"alt_feet":896,"alt_meters":273.1},
        {"name":"Orlando International Airport","icao":"KMCO","iata":"MCO","location":"Orlando","countryiso2":"US","lat":28.429399,"lon":-81.308998,"alt_feet":96,"alt_meters":29.26},
        {"name":"Cincinnati Northern Kentucky International Airport","icao":"KCVG","iata":"CVG","location":"Cincinnati / Covington","countryiso2":"US","lat":39.048801,"lon":-84.667801,"alt_feet":896,"alt_meters":273.1}]}
        """;

    private readonly FakeClock _clock = new();
    private readonly FakeNet _net = new();
    private readonly Routes _routes;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public RoutesTests() => _routes = new Routes(new RoutesOptions(), new FakeClients(_net), new Airports(), _clock, NullLogger<Routes>.Instance);

    [Fact]
    public async Task A_route_is_asked_for_once_a_day()
    {
        _net.Answer = _ => FakeNet.Json(Delta2824);
        var route = await _routes.FindAsync("DAL2824", Cancel);
        Assert.Equal(["CVG", "MCO", "CVG"], route!.Select(stop => stop.Iata));
        _clock.Pass(TimeSpan.FromHours(23));
        await _routes.FindAsync("DAL2824", Cancel);
        Assert.Equal("https://vrs-standing-data.adsb.lol/routes/DA/DAL2824.json", Assert.Single(_net.Urls));
        _clock.Pass(TimeSpan.FromHours(2));
        await _routes.FindAsync("DAL2824", Cancel);
        Assert.Equal(2, _net.Asked.Count);
    }

    [Fact]
    public async Task An_unknown_callsign_is_remembered_for_a_day_and_a_fault_for_minutes()
    {
        Assert.Null(await _routes.FindAsync("DAL9999", Cancel));
        _clock.Pass(TimeSpan.FromHours(23));
        Assert.Null(await _routes.FindAsync("DAL9999", Cancel));
        Assert.Single(_net.Asked);

        _net.Answer = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Null(await _routes.FindAsync("DAL2824", Cancel));
        _clock.Pass(TimeSpan.FromMinutes(6));
        _net.Answer = _ => FakeNet.Json(Delta2824);
        Assert.NotNull(await _routes.FindAsync("DAL2824", Cancel));
    }

    [Theory]
    [InlineData("../../etc")]
    [InlineData("DAL/24")]
    [InlineData("DA")]
    public async Task Only_callsigns_go_into_the_address(string callsign)
    {
        Assert.Null(await _routes.FindAsync(callsign, Cancel));
        Assert.Empty(_net.Asked);
    }
}

public sealed class ReferenceTests
{
    [Theory]
    [InlineData("KMCO", "Orlando Intl")]
    [InlineData("KCVG", "Cincinnati Northern Kentucky Intl")]
    public void Airport_names_have_a_short_form(string code, string name) => Assert.Equal(name, new Airports().Find(code)?.ShortName);

    [Fact]
    public void Airports_are_found_by_code_name_and_city()
    {
        var airports = new Airports();
        Assert.Equal("KCVG", airports.Search("cvg", 5).First().Icao);
        Assert.Equal("KCVG", airports.Search("KCVG", 5).First().Icao);
        Assert.Contains(airports.Search("cincin", 5), airport => airport.Icao == "KCVG");
        Assert.Contains(airports.Search("zurich", 5), airport => airport.Icao == "LSZH");
        Assert.Empty(airports.Search("xyzzyplugh", 5));
    }

    [Theory]
    [InlineData("a44cfd", "United States")]
    [InlineData("406a12", "United Kingdom")]
    [InlineData("3c6444", "Germany")]
    [InlineData("c01234", "Canada")]
    [InlineData("4b1234", "Switzerland")]
    public void The_address_says_where_an_aircraft_is_registered(string hex, string country) => Assert.Equal(country, new Countries().Of(hex));

    [Fact]
    public void An_address_from_no_country_has_none()
    {
        Assert.Null(new Countries().Of("~29a1b2"));
        Assert.Null(new Countries().Of("000000"));
    }

    [Theory]
    [InlineData("B738", "Boeing", "737-800", "Boeing 737-800", "Airliner")]
    [InlineData("A388", "Airbus", "A380-800", "Airbus A380-800", "Airliner")]
    public void Type_codes_have_names(string code, string manufacturer, string model, string name, string kind)
    {
        var type = new AircraftTypes().Find(code)!;
        Assert.Equal((manufacturer, model, name, kind), (type.Manufacturer, type.Model, type.Name, type.Kind));
    }

    [Theory]
    [InlineData("regional", 2_300, 1_429, 180, 430)] // just off the runway
    [InlineData("jet", 12_000, 600, 470, 470)] // already faster than that
    [InlineData("jet", 36_000, 600, 390, 390)] // cruising into the wind
    [InlineData("jet", 9_000, 60, 250, 250)] // coming in
    [InlineData("light", 2_300, 400, 110, 110)] // as fast as it gets
    public void A_climb_says_nothing_about_the_rest_of_the_way(string shape, int altitude, double remaining, int speed, int expected) =>
        Assert.Equal(expected, FlightDetails.Pace(new Aircraft { Hex = "a06f5a", Shape = shape, Lat = 39, Lon = -84.6, Altitude = altitude, Speed = speed, PositionAt = 0 }, remaining, speed));
}
