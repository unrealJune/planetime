using System.Globalization;
using System.Text.Json;

namespace Planetime.Server.Aero;

/// <summary>Whether a request may go out, or why not. The names are also the words telemetry uses.</summary>
public enum Spending { Allowed, Budget, Pace, Ledger }

/// <summary>
/// Counts what this month's AeroAPI requests cost, on disk, and refuses the one that would pass the budget.
/// Money is counted before a request goes out, and a ledger that cannot be read or written refuses everything:
/// every doubt ends with less being spent.
/// </summary>
public sealed class AeroLedger(AeroOptions options, ServerOptions server, TimeProvider clock, ILogger<AeroLedger> logger)
{
    private readonly string _path = Path.Combine(server.DataDir, "aeroapi", "ledger.json");
    private readonly Lock _gate = new();
    private readonly Queue<DateTimeOffset> _lastMinute = new();
    private Month? _month;
    private bool _broken;

    public decimal SpentUsd { get { lock (_gate) return Load()?.SpentUsd ?? 0; } }

    public Spending Spend(decimal cost)
    {
        lock (_gate)
        {
            if (Load() is not { } month) return Spending.Ledger;
            if (month.SpentUsd + cost > options.MonthlyBudgetUsd)
            {
                if (!month.Stopped) logger.LogWarning("AeroAPI stops until next month: {Spent} of {Budget} USD is spent", month.SpentUsd, options.MonthlyBudgetUsd);
                _month = month with { Stopped = true };
                return Spending.Budget;
            }

            var now = clock.GetUtcNow();
            while (_lastMinute.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromMinutes(1)) _lastMinute.Dequeue();
            if (_lastMinute.Count >= options.RequestsPerMinute) return Spending.Pace;

            if (!Save(month with { SpentUsd = month.SpentUsd + cost, ResultSets = month.ResultSets + 1 })) return Spending.Ledger;
            _lastMinute.Enqueue(now);
            return Spending.Allowed;
        }
    }

    private Month? Load()
    {
        if (_broken) return null;
        var current = clock.GetUtcNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (_month is null && File.Exists(_path))
        {
            try
            {
                _month = JsonSerializer.Deserialize<Month>(File.ReadAllBytes(_path)) ?? throw new JsonException("The ledger is empty.");
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                _broken = true;
                logger.LogError("AeroAPI is off: {Path} cannot be read ({Reason}). Check this month's usage at FlightAware, then delete the file", _path, error.GetType().Name);
                return null;
            }
        }
        return _month?.Name == current ? _month : _month = new Month(current, 0, 0);
    }

    private bool Save(Month month)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllBytes(_path + ".new", JsonSerializer.SerializeToUtf8Bytes(month));
            File.Move(_path + ".new", _path, overwrite: true);
            _month = month;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogError("AeroAPI was not asked: the ledger cannot be written ({Reason})", error.GetType().Name);
            return false;
        }
    }

    private sealed record Month(string Name, decimal SpentUsd, int ResultSets)
    {
        [System.Text.Json.Serialization.JsonIgnore] public bool Stopped { get; init; }
    }
}
