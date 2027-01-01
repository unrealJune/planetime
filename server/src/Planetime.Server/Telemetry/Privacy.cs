using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;

namespace Planetime.Server.Telemetry;

/// <summary>
/// The last thing telemetry passes before it leaves. Addresses here hold positions, call signs and what somebody
/// typed, and libraries put addresses into attributes. So this is a list of what may go, not of what may not:
/// whatever a library starts to add one day is dropped until somebody has looked at it.
/// </summary>
public static class Privacy
{
    private static readonly HashSet<string> Allowed =
    [
        "http.request.method", "http.response.status_code", "http.route", "error.type", "network.protocol.version",
        "planetime.client", "planetime.source", "planetime.kind", "planetime.outcome", "planetime.state", "planetime.age_ms",
        "planetime.count", "planetime.cache", "planetime.result", "planetime.signal",
        // What our own log lines name.
        "Method", "Route", "Status", "Milliseconds", "Seconds", "Source", "Count", "Remaining", "Reason", "What", "Spent", "Budget",
        "Version", "Sources", "Plans", "Mode", "Signal",
    ];

    /// <summary>The library metrics worth keeping. The rest count connections by host and address.</summary>
    private static readonly HashSet<string> LibraryMetrics =
        ["http.server.request.duration", "http.server.active_requests", "http.client.request.duration", "aspnetcore.rate_limiting.requests"];

    private static readonly string[] MetricTags =
        ["http.request.method", "http.response.status_code", "http.route", "error.type", "planetime.client", "aspnetcore.rate_limiting.result"];

    /// <summary>Our own metrics and the runtime's as they are, a few of the libraries' without their addresses, and nothing else.</summary>
    public static MetricStreamConfiguration? View(Instrument instrument) =>
        instrument.Meter.Name is Measures.Name or "System.Runtime" ? null
        : LibraryMetrics.Contains(instrument.Name) ? new MetricStreamConfiguration { TagKeys = MetricTags }
        : MetricStreamConfiguration.Drop;

    /// <summary>The types of an exception and its causes, and where they happened. Messages quote addresses and what could not be parsed.</summary>
    private static string StackOf(Exception? error)
    {
        List<string> parts = [];
        for (; error is not null; error = error.InnerException) parts.Add($"{error.GetType().FullName}\n{new StackTrace(error)}");
        return string.Join("\n", parts);
    }

    public sealed class Spans : BaseProcessor<Activity>
    {
        private const string ExceptionEvent = "exception";

        // An event cannot be changed once it is on a span, and HttpClient writes exceptions there by itself. This is asked just before.
        private readonly ActivityListener _exceptions = new()
        {
            ShouldListenTo = _ => true,
            ExceptionRecorder = (Activity _, Exception error, ref TagList tags) =>
            {
                tags.Add("exception.message", "");
                tags.Add("exception.stacktrace", StackOf(error));
            },
        };

        public Spans() => ActivitySource.AddActivityListener(_exceptions);

        public override void OnEnd(Activity span)
        {
            foreach (var (key, _) in span.TagObjects.Where(tag => !Allowed.Contains(tag.Key)).ToList()) span.SetTag(key, null);
            // Some libraries describe an error with the exception's message.
            if (span.StatusDescription is not null) span.SetStatus(span.Status);
            // This one comes from whoever made the request.
            span.TraceStateString = null;
            // No other event is known, and one that is not known cannot be cleaned. Losing the span is the safe side.
            if (span.Events.Any(added => added.Name != ExceptionEvent)) span.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _exceptions.Dispose();
            base.Dispose(disposing);
        }
    }

    public sealed class Logs : BaseProcessor<LogRecord>
    {
        private const string Template = "{OriginalFormat}";

        public override void OnEnd(LogRecord record)
        {
            var values = record.Attributes ?? [];
            if (!values.Any(value => value.Key == Template) || values.Any(value => value.Key != Template && !Allowed.Contains(value.Key)))
            {
                // A value nobody has looked at is in this line, so it goes out with the blanks still in it.
                record.FormattedMessage = null;
                record.Body = values.FirstOrDefault(value => value.Key == Template).Value as string ?? "(a message without a template)";
            }

            List<KeyValuePair<string, object?>> kept = [.. values.Where(value => value.Key == Template || Allowed.Contains(value.Key))];
            if (record.Exception is { } error)
            {
                kept.Add(new("exception.type", error.GetType().FullName));
                kept.Add(new("exception.stacktrace", StackOf(error)));
                record.Exception = null;
            }
            record.Attributes = kept;
        }
    }
}
