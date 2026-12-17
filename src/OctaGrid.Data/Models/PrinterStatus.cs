using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// The last state the printer's agent reported, stored so the backend knows it without live telemetry.
/// Part of the <see cref="Printer"/> aggregate; changed only through <see cref="Printer.ObserveState"/>.
/// </summary>
public sealed class PrinterStatus
{
    public Guid PrinterId { get; private set; }

    /// <summary>The last reported state; null until the agent reports one.</summary>
    public UniversalPrinterState? State { get; private set; }

    /// <summary>When the agent saw <see cref="State"/>.</summary>
    public DateTimeOffset? ObservedAt { get; private set; }

    /// <summary>When the printer was last reported in a state other than offline.</summary>
    public DateTimeOffset? LastSeenAt { get; private set; }

    private List<PrinterActionAbsence> _missingActions = [];

    /// <summary>The actions users changed that the printer's connector left out when its agent last listed them.</summary>
    public IReadOnlyList<PrinterActionAbsence> MissingActions => _missingActions;

    /// <summary>Whether <see cref="MissingActions"/> lists any, so the printers to count are found without reading the list.</summary>
    public bool HasMissingActions { get; private set; }

    internal void SetMissingActions(List<PrinterActionAbsence> missing)
    {
        _missingActions = missing;
        HasMissingActions = missing.Count > 0;
    }

    /// <returns>True when the state was recorded; false when it is older than the stored one.</returns>
    internal bool Observe(UniversalPrinterState state, DateTimeOffset at)
    {
        if (ObservedAt is { } last && at < last)
        {
            return false;
        }

        State = state;
        ObservedAt = at;
        if (state != UniversalPrinterState.Offline)
        {
            LastSeenAt = at;
        }

        return true;
    }
}
