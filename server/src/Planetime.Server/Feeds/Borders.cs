namespace Planetime.Server.Feeds;

/// <summary>Each place belongs to the first source that covers it, and only that one says who is there.</summary>
public sealed class Borders(IEnumerable<Feed> feeds)
{
    /// <summary>The place is in nobody's area.</summary>
    public const int Nobody = int.MaxValue;

    private readonly Feed[] _feeds = [.. feeds];

    /// <summary>The place in the list of the source that somewhere belongs to, 0 for the first.</summary>
    public int Of(double lat, double lon)
    {
        for (var i = 0; i < _feeds.Length; i++)
        {
            if (_feeds[i].Covers(lat, lon)) return i;
        }
        return Nobody;
    }

    /// <summary>
    /// Whether somebody answers for this place in particular. Whoever they leave out there, they may leave out on purpose, and
    /// nobody else may be quoted on it.
    /// </summary>
    public bool IsKept(double lat, double lon) => Of(lat, lon) is var owner and not Nobody && !_feeds[owner].CoversEverything;
}
