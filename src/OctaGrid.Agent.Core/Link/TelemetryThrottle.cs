using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Sends the telemetry of the printers somebody shows, each at most once per <see cref="Interval"/>. A report that comes
/// sooner waits and is replaced by newer ones, so the last values always arrive. A change of what users act on (the
/// state, a condition, a target temperature) is sent at once. Thread-safe.
/// </summary>
internal sealed class TelemetryThrottle : IDisposable
{
    /// <summary>
    /// The shortest time between two reports of a printer in which nothing urgent changed. Below the second between two
    /// history samples (<see cref="Events.PrinterTelemetryLogOptions.MinInterval"/>), so a sample is sent before the next
    /// one is taken, and a printer that reports once a second is not always shown a report behind.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(900);

    // Held while a report is sent, so one that waited never follows a newer one.
    private readonly Lock _gate = new();
    private readonly Action<PrinterTelemetryReported> _send;
    private readonly TimeProvider _time;
    private readonly Dictionary<Guid, WatchedPrinter> _watched = [];

    /// <param name="send">Called with the lock held and from any thread, so it must return at once and never call back.</param>
    /// <param name="time">The clock the interval is measured with.</param>
    public TelemetryThrottle(Action<PrinterTelemetryReported> send, TimeProvider time)
    {
        _send = send;
        _time = time;
    }

    /// <summary>Replaces the printers whose telemetry is sent. What waits for a printer that is no longer listed is dropped.</summary>
    public void SetWatched(IReadOnlyCollection<Guid> printerIds)
    {
        lock (_gate)
        {
            foreach (var printerId in _watched.Keys.Except(printerIds).ToList())
            {
                _watched[printerId].Timer.Dispose();
                _watched.Remove(printerId);
            }

            foreach (var printerId in printerIds)
            {
                if (!_watched.ContainsKey(printerId))
                {
                    var printer = new WatchedPrinter();
                    printer.Timer = _time.CreateTimer(_ => OnIntervalEnded(printerId, printer), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    _watched[printerId] = printer;
                }
            }
        }
    }

    /// <summary>Sends the report now or when the printer's interval ends. Does nothing for a printer that is not watched.</summary>
    public void Report(PrinterTelemetryReported reported)
    {
        lock (_gate)
        {
            if (!_watched.TryGetValue(reported.Telemetry.PrinterId, out var printer))
            {
                return;
            }

            if (printer.Waiting?.Sample is { } sample)
            {
                if (reported.Sample is null)
                {
                    reported = reported with { Sample = sample };
                }
                else
                {
                    // Both carry a sample of the history, and one report has room for one.
                    Send(printer, printer.Waiting);
                }
            }

            if (printer.IntervalRuns && !IsUrgent(printer.LastSent, reported.Telemetry))
            {
                printer.Waiting = reported;
            }
            else
            {
                Send(printer, reported);
            }
        }
    }

    public void Dispose() => SetWatched([]);

    private void OnIntervalEnded(Guid printerId, WatchedPrinter printer)
    {
        lock (_gate)
        {
            if (_watched.GetValueOrDefault(printerId) != printer)
            {
                return;
            }

            printer.IntervalRuns = false;
            if (printer.Waiting is { } waiting)
            {
                Send(printer, waiting);
            }
        }
    }

    private void Send(WatchedPrinter printer, PrinterTelemetryReported reported)
    {
        printer.Waiting = null;
        printer.LastSent = reported.Telemetry;
        printer.IntervalRuns = true;
        printer.Timer.Change(Interval, Timeout.InfiniteTimeSpan);
        _send(reported);
    }

    // Messages of conditions are left out: some count down, and a new text may wait a second.
    private static bool IsUrgent(PrinterTelemetry? last, PrinterTelemetry next) =>
        last is null
        || last.State != next.State
        || !last.Conditions.Select(c => (c.Code, c.Severity)).SequenceEqual(next.Conditions.Select(c => (c.Code, c.Severity)))
        || !last.Temperatures.Select(t => (t.Id, t.Target)).SequenceEqual(next.Temperatures.Select(t => (t.Id, t.Target)));

    private sealed class WatchedPrinter
    {
        public bool IntervalRuns { get; set; }

        public PrinterTelemetry? LastSent { get; set; }

        public ITimer Timer { get; set; } = null!;

        public PrinterTelemetryReported? Waiting { get; set; }
    }
}
