namespace Planetime.Server.Feeds;

/// <summary>How long to wait between two looks at the same sky. No interval means the day's allowance is spent.</summary>
public readonly record struct Pace(TimeSpan? Interval, bool Slowed)
{
    /// <summary>Slows down in steps as the day's allowance runs low, so that it lasts until the reset instead of ending at noon.</summary>
    public static Pace For(Allowance allowance, FeedsOptions options)
    {
        if (allowance.Limit is not > 0) return new Pace(TimeSpan.FromMilliseconds(options.IntervalMs), false);
        if (allowance.Remaining <= Reserve(allowance, options)) return new Pace(null, true);

        var usual = allowance.Limit >= options.FastLimit ? options.FastIntervalMs : options.IntervalMs;
        var left = (double)allowance.Remaining / allowance.Limit.Value;
        var factor = left switch { > 0.5 => 1, >= 0.25 => 1.5, >= 0.1 => 4, _ => 15 };
        return new Pace(TimeSpan.FromMilliseconds(usual * factor), factor > 1);
    }

    private static int Reserve(Allowance allowance, FeedsOptions options) => (int)Math.Ceiling(allowance.Limit!.Value * options.ReservePercent / 100.0);
}
