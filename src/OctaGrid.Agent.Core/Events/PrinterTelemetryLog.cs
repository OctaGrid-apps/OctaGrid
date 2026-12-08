using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Messaging;

namespace OctaGrid.Agent.Core.Events;

/// <summary>
/// Remembers each printer's last snapshot and recent readings, in a fixed-size history per printer, so a client that opens
/// a printer later can show its state and draw what it missed. Every printer the agent runs is recorded, whether or not a
/// client is watching it.
/// <para>
/// Every snapshot holds the complete set of the printer's sensors (<see cref="PrinterTelemetry.Temperatures"/>), so a
/// sample is made from one snapshot alone, with a reading per sensor whose value is known. Snapshots are expected as
/// <see cref="PrinterTelemetrySanitizer"/> returned them. The history lives in memory and starts empty when the agent
/// starts.
/// </para>
/// </summary>
public sealed class PrinterTelemetryLog
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Journal> _journals = [];
    private readonly TimeProvider _timeProvider;

    public PrinterTelemetryLog(TimeProvider? timeProvider = null, PrinterTelemetryLogOptions? options = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        Options = options ?? new PrinterTelemetryLogOptions();
    }

    /// <summary>The limits this log enforces.</summary>
    public PrinterTelemetryLogOptions Options { get; }

    /// <summary>
    /// Takes in a snapshot and returns the sample stored from it, or null when none was stored: no sensor of the snapshot
    /// had a value, or it came less than <see cref="PrinterTelemetryLogOptions.MinInterval"/> after the previous sample.
    /// </summary>
    public TelemetrySample? Record(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        lock (_gate)
        {
            var journal = GetJournal(telemetry.PrinterId);
            journal.Latest = telemetry;

            var now = _timeProvider.GetUtcNow();
            // A clock that stepped backwards stores at once: waiting for the old time to come round again would leave a
            // hole as long as the step.
            if (journal.Samples.Count > 0
                && now >= journal.LastTime
                && now - journal.LastTime < Options.MinInterval)
            {
                return null;
            }

            var readings = ToReadings(telemetry.Temperatures);
            if (readings.Count == 0)
            {
                return null;
            }

            var sample = new TelemetrySample(now, readings);
            journal.Samples.Enqueue(sample);
            journal.LastTime = now;
            while (journal.Samples.Count > Options.Capacity)
            {
                journal.Samples.Dequeue();
            }

            return sample;
        }
    }

    /// <summary>
    /// A printer's last snapshot and stored samples, oldest first, taken together so the two match. A printer that has
    /// reported nothing is offline with no history.
    /// </summary>
    /// <param name="printerId">The printer.</param>
    /// <param name="after">
    /// The time of the last sample the caller has, to get only what came after it; null returns everything kept.
    /// </param>
    public PrinterBackfill Get(Guid printerId, DateTimeOffset? after)
    {
        lock (_gate)
        {
            if (!_journals.TryGetValue(printerId, out var journal))
            {
                return new PrinterBackfill(printerId, new PrinterTelemetry(printerId), []);
            }

            var samples = after is { } cursor
                ? journal.Samples.Where(s => s.Time > cursor).ToList()
                : journal.Samples.ToList();
            return new PrinterBackfill(printerId, journal.Latest ?? new PrinterTelemetry(printerId), samples);
        }
    }

    /// <summary>The file of the print job the printer last reported, or null when it reported none.</summary>
    public string? CurrentFileName(Guid printerId)
    {
        lock (_gate)
        {
            return _journals.TryGetValue(printerId, out var journal) ? journal.Latest?.PrintStatus.FileName : null;
        }
    }

    /// <summary>Forgets the history of every printer that is not in <paramref name="printerIds"/>.</summary>
    public void Retain(IReadOnlyCollection<Guid> printerIds)
    {
        var keep = printerIds.ToHashSet();
        lock (_gate)
        {
            foreach (var id in _journals.Keys.Where(id => !keep.Contains(id)).ToList())
            {
                _journals.Remove(id);
            }
        }
    }

    // Callers hold the lock.
    private Journal GetJournal(Guid printerId)
    {
        if (!_journals.TryGetValue(printerId, out var journal))
        {
            journal = new Journal();
            _journals[printerId] = journal;
        }

        return journal;
    }

    private static List<TelemetryReading> ToReadings(IReadOnlyList<TemperatureSensor> temperatures)
    {
        var readings = new List<TelemetryReading>(temperatures.Count);
        foreach (var sensor in temperatures)
        {
            // A reading needs a measured value; a heater whose target alone is known has none yet.
            if (sensor.Current is { } current)
            {
                readings.Add(new TelemetryReading(sensor.Id, current, sensor.Target));
            }
        }

        return readings;
    }

    private sealed class Journal
    {
        public DateTimeOffset LastTime { get; set; }

        public PrinterTelemetry? Latest { get; set; }

        public Queue<TelemetrySample> Samples { get; } = new();
    }
}
