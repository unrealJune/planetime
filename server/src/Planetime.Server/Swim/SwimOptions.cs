using Planetime.Server.Feeds;
using Planetime.Server.Flights;

namespace Planetime.Server.Swim;

/// <summary>The <c>Swim</c> section: the service in <c>swim/</c>, which has the whole sky over the United States in memory.</summary>
public sealed record SwimOptions
{
    /// <summary>Name of the source. The FAA's terms don't let it be called theirs.</summary>
    public const string Name = "SWIM";

    /// <summary>Where the service answers, like <c>http://planetime-swim:8090</c>. Empty means there is none.</summary>
    public string Url { get; init; } = "";

    /// <summary>
    /// Ask nobody else for positions and routes. Turned off, the other sources show the rest of the world, and stand in
    /// when this one fails.
    /// </summary>
    public bool Only { get; init; } = true;

    public bool Enabled => Url != "";

    /// <summary>The sources with this one in front of the others, or instead of them.</summary>
    public FeedsOptions Lead(FeedsOptions feeds)
    {
        if (!Enabled) return feeds;
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) throw new InvalidOperationException("Swim:Url is not an http address.");
        var source = new FeedOptions
        {
            Name = Name,
            BaseUrl = Url.TrimEnd('/') + "/v2",
            PointPath = "point/{lat}/{lon}/{radius}",
            CallsignPath = "callsign/{callsign}",
            RegistrationPath = "registration/{registration}",
            HexPath = "hex/{hex}",
            MinIntervalMs = 0,
            MaxRadiusNm = 1000,
            IntervalMs = Math.Min(feeds.IntervalMs, feeds.FastIntervalMs),
            Coverage = SwimCoverage.Area,
            Attribution = new AttributionOptions { Text = "SWIM", Detail = "Flights over the United States, processed by this server", Url = "https://www.faa.gov/air_traffic/technology/swim" },
        };
        return feeds with { Sources = Only ? [source] : [source, .. feeds.Sources] };
    }

    /// <summary>A filed plan says where a flight goes, so nobody has to be asked what it usually does.</summary>
    public RoutesOptions Lead(RoutesOptions routes) => Enabled && Only ? routes with { UrlTemplate = "" } : routes;
}
