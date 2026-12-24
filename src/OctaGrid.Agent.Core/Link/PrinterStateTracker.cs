using System.Collections.Concurrent;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Remembers the last state change of each printer, tells when a snapshot makes a new one and lists the last ones for a
/// backend that may have missed them. Safe to call from the connector threads that report telemetry.
/// </summary>
public sealed class PrinterStateTracker
{
    private readonly ConcurrentDictionary<Guid, LastChanges> _printers = new();
    private readonly TimeProvider _time;

    public PrinterStateTracker(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Returns the change the snapshot makes, or null when the printer's state is what it was.</summary>
    public PrinterStateChanged? Observe(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        PrinterStateChanged? change = null;
        _printers.AddOrUpdate(
            telemetry.PrinterId,
            _ => Next(change = Change(telemetry, previous: null), print: null),
            (_, last) =>
            {
                if (last.Change.Current == telemetry.State)
                {
                    change = null;
                    return last;
                }

                change = Change(telemetry, last.Change.Current);
                return Next(change, last.Print);
            });

        return change;
    }

    /// <summary>
    /// The last changes of each printer, for a backend that may have missed them or changes before them: the one that
    /// tells how its last print stands, then the one to the state it is in now, when that is another one. They keep the
    /// time they happened but have no previous state, which is how a change after a gap is reported.
    /// </summary>
    public IReadOnlyList<PrinterStateChanged> LastReported() =>
        _printers.Values
            .SelectMany(last => last.Print is null || last.Print == last.Change ? new[] { last.Change } : [last.Print, last.Change])
            .Select(change => change with { Previous = null })
            .ToList();

    private PrinterStateChanged Change(PrinterTelemetry telemetry, UniversalPrinterState? previous) =>
        new(telemetry.PrinterId, previous, telemetry.State, telemetry.PrintStatus?.FileName, _time.GetUtcNow())
        {
            Print = Summarize(telemetry),
        };

    private static LastChanges Next(PrinterStateChanged change, PrinterStateChanged? print) =>
        new(change, TellsAboutPrint(change, print?.Current) ? change : print);

    // Follows what the backend makes of the states: the first end state after printing is the print's outcome, idle ends
    // a print only when no end state did, and the other states say nothing about it. An end state after idle belongs to
    // a print only when that print ran unseen; a fault then can be the printer's own.
    private static bool TellsAboutPrint(PrinterStateChanged change, UniversalPrinterState? print)
    {
        var isOpen = print is null or UniversalPrinterState.Printing or UniversalPrinterState.Paused;
        var followsGap = change.Previous is null or UniversalPrinterState.Offline or UniversalPrinterState.Connecting;
        return change.Current switch
        {
            UniversalPrinterState.Printing or UniversalPrinterState.Paused => true,
            UniversalPrinterState.Completed or UniversalPrinterState.Cancelled or UniversalPrinterState.Failed =>
                isOpen || (print == UniversalPrinterState.Idle && followsGap),
            UniversalPrinterState.Error or UniversalPrinterState.Idle => isOpen,
            _ => false,
        };
    }

    private static PrintSummary? Summarize(PrinterTelemetry telemetry)
    {
        var status = telemetry.PrintStatus;
        var failure = FailureMessage(telemetry);
        if (status is null && failure is null)
        {
            return null;
        }

        var summary = new PrintSummary
        {
            PrintDuration = status?.PrintDuration,
            TotalDuration = status?.TotalDuration,
            Progress = status?.Progress,
            CurrentLayer = status?.CurrentLayer,
            LayersCount = status?.LayersCount,
            FilamentUsedMm = status?.FilamentUsedMm,
            FailureMessage = failure,
        };
        return summary == new PrintSummary() ? null : summary;
    }

    // Connectors explain a failed print through the conditions they report; the most severe one is the reason.
    // An identity that waits for the user is about the connection, not the print.
    private static string? FailureMessage(PrinterTelemetry telemetry)
    {
        if (telemetry.State is not (UniversalPrinterState.Failed or UniversalPrinterState.Error))
        {
            return null;
        }

        var message = telemetry.Conditions
            .Where(c => c.IdentityToTrust is null && c.Severity >= PrinterSeverity.Warning && !string.IsNullOrWhiteSpace(c.Message))
            .OrderByDescending(c => c.Severity)
            .Select(c => c.Message.Trim())
            .FirstOrDefault();
        return message is { Length: > PrintSummary.MaxFailureMessageLength } ? message[..PrintSummary.MaxFailureMessageLength] : message;
    }

    /// <summary>Forgets the printers the agent no longer runs, so one it gets back starts without a previous state.</summary>
    public void Retain(IReadOnlyCollection<Guid> printerIds)
    {
        foreach (var printerId in _printers.Keys.Except(printerIds))
        {
            _printers.TryRemove(printerId, out _);
        }
    }

    /// <param name="Change">The printer's last change.</param>
    /// <param name="Print">The change that tells how its last print stands, if any; can be <paramref name="Change"/>.</param>
    private sealed record LastChanges(PrinterStateChanged Change, PrinterStateChanged? Print);
}
