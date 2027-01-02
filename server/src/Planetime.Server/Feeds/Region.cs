using Planetime.Server.Geo;

namespace Planetime.Server.Feeds;

/// <summary>A circle that is asked about, and how that went. Changed only by <see cref="LiveFeed"/>, one at a time.</summary>
internal sealed class Region(Circle circle, List<Feed> feeds, int lead = 0)
{
    public Circle Circle { get; } = circle;

    /// <summary>Those that know the place, in order.</summary>
    public List<Feed> Feeds { get; } = feeds;

    /// <summary>
    /// The first of all sources that this region speaks for. A piece of the net leaves what belongs to those before it to
    /// them, because they have a piece of their own there.
    /// </summary>
    public int Lead { get; } = lead;

    /// <summary>When somebody last looked here. In Unix milliseconds, 0 for never.</summary>
    public long WantedAt { get; set; }
    public Refresh? Refresh { get; set; }
    public long? FetchedAt { get; set; }
    public Feed? Source { get; set; }

    /// <summary>How many aircraft the last answer had.</summary>
    public int? Count { get; set; }
}

internal class Refresh
{
    public Task Done { get; set; } = Task.CompletedTask;
    public int Waiting { get; set; }
    public bool Ahead { get; init; }
    public CancellationTokenSource Left { get; } = new();

    /// <summary>It never got to ask anybody, because everyone had left.</summary>
    public bool GivenUp { get; set; }

    /// <summary>Somebody was asked, and nobody had an answer.</summary>
    public bool Failed { get; set; }
}
