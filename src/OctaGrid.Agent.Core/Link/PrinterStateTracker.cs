using System.Collections.Concurrent;
using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.AgentLink.Notifications;

namespace OctaGrid.Agent.Core.Link;

/// <summary>
/// Remembers the last <see cref="UniversalPrinterState"/> of each printer and tells when a snapshot changes it.
/// Safe to call from the connector threads that report telemetry.
/// </summary>
public sealed class PrinterStateTracker
{
    private readonly ConcurrentDictionary<Guid, UniversalPrinterState> _states = new();
    private readonly TimeProvider _time;

    public PrinterStateTracker(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Returns the change the snapshot makes, or null when the printer's state is what it was.</summary>
    public PrinterStateChanged? Observe(PrinterTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);

        UniversalPrinterState? previous = null;
        var current = telemetry.State;
        var changed = false;
        _states.AddOrUpdate(
            telemetry.PrinterId,
            _ =>
            {
                previous = null;
                changed = true;
                return current;
            },
            (_, last) =>
            {
                previous = last;
                changed = last != current;
                return current;
            });

        return changed
            ? new PrinterStateChanged(telemetry.PrinterId, previous, current, telemetry.PrintStatus?.FileName, _time.GetUtcNow())
            {
                Print = Summarize(telemetry),
            }
            : null;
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
        foreach (var printerId in _states.Keys.Except(printerIds))
        {
            _states.TryRemove(printerId, out _);
        }
    }
}
