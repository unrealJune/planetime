using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>The <c>Feeds</c> section.</summary>
public sealed record FeedsOptions
{
    /// <summary>
    /// Where positions come from, tried in order: the next is asked when the one before fails, has used up its day or
    /// does not cover the place.
    /// </summary>
    public List<FeedOptions> Sources { get; init; } = [];

    /// <summary>Development only: serve the simulated sky. <c>true</c>, or a state to show: <c>slowed</c>, <c>exhausted</c>, <c>down</c>.</summary>
    public string Replay { get; init; } = "";

    /// <summary>Time between two looks at the same sky while the day's allowance is healthy.</summary>
    public int IntervalMs { get; init; } = 8000;

    /// <summary>The same, for a source that allows at least <see cref="FastLimit"/> requests a day.</summary>
    public int FastIntervalMs { get; init; } = 5000;
    public int FastLimit { get; init; } = 5000;

    /// <summary>The part of each day's allowance that polling leaves for searches.</summary>
    public int ReservePercent { get; init; } = 5;

    public WorldOptions World { get; init; } = new();
}

/// <summary>The <c>Feeds:World</c> section: keeping the busy parts of the world in memory.</summary>
public sealed record WorldOptions
{
    public bool Enabled { get; init; } = true;

    /// <summary>At least this long between two of its requests.</summary>
    public int IntervalMs { get; init; } = 1500;

    /// <summary>It stops this long after somebody last looked. 0 goes on when nobody does.</summary>
    public int MinutesAfterLook { get; init; }
}

/// <summary>One source of live positions that answers in readsb's JSON.</summary>
public sealed record FeedOptions
{
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string BaseUrl { get; init; } = "";

    /// <summary>Path templates below <see cref="BaseUrl"/>. An empty one means the source cannot look that up.</summary>
    public string PointPath { get; init; } = "";
    public string CallsignPath { get; init; } = "";
    public string RegistrationPath { get; init; } = "";
    public string HexPath { get; init; } = "";

    public string ApiKey { get; init; } = "";
    public string ApiKeyHeader { get; init; } = "x-api-key";

    /// <summary>Requests a day, until the source's own headers say otherwise. 0 means it sets no daily limit.</summary>
    public int RequestsPerDay { get; init; }
    public int MinIntervalMs { get; init; } = 1000;
    public int MaxRadiusNm { get; init; } = 250;

    /// <summary>Time between two looks at the same sky, where it differs from <see cref="FeedsOptions.IntervalMs"/>.</summary>
    public int? IntervalMs { get; init; }

    /// <summary>The part of the world this source knows. Null is all of it.</summary>
    public Area? Coverage { get; init; }

    public AttributionOptions Attribution { get; init; } = new();
}

public sealed record AttributionOptions
{
    public string Text { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Url { get; init; } = "";
}
