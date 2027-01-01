namespace Planetime.Server.Feeds.Replay;

/// <summary>
/// Fills the store as if this server had been watching all along, so a flight opened in the first second already
/// has its trail. Polling then adds to it as usual.
/// </summary>
public sealed class ReplayHistory(ReplaySky sky, AircraftStore store, ReplayMode mode, TimeProvider clock) : BackgroundService
{
    private readonly Dictionary<string, int> _laps = [];

    public override Task StartAsync(CancellationToken cancel)
    {
        Watch();
        return base.StartAsync(cancel);
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        // In the broken states the sky stands still, which is the point of them.
        if (mode is ReplayMode.Down or ReplayMode.Exhausted) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        try { while (await timer.WaitForNextTickAsync(stopping)) Watch(); }
        catch (OperationCanceledException) { }
    }

    private void Watch()
    {
        var now = clock.GetUtcNow();
        var reportedAt = now.ToUnixTimeMilliseconds();
        var laps = sky.Laps(now).ToDictionary(pair => pair.Hex, pair => pair.Lap);
        List<Aircraft> seen = [];
        foreach (var aircraft in sky.At(now))
        {
            if (_laps.TryGetValue(aircraft.Hex, out var lap) && lap == laps[aircraft.Hex])
            {
                seen.Add(aircraft);
                continue;
            }
            _laps[aircraft.Hex] = laps[aircraft.Hex];
            store.Seed(aircraft, sky.Past(aircraft.Hex, now), reportedAt);
        }
        store.Apply(seen, reportedAt);
    }
}
