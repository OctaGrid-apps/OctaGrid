using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>What the dashboard is filtered by. Cards hide the other printers; places dim them, so nothing moves.</summary>
/// <param name="ConnectorId">The connector, or null for every connector.</param>
/// <param name="Status">The printer state, or null for every state.</param>
/// <param name="Search">Text the printer's name or position contains; empty for every printer.</param>
public sealed record PrinterFilter(string? ConnectorId, UniversalPrinterState? Status, string Search)
{
    /// <param name="name">The printer's name.</param>
    /// <param name="connectorId">The connector that talks to it.</param>
    /// <param name="printer">What it reports; null for a disabled printer, which reports nothing.</param>
    /// <param name="address">Where it stands; null when it is in no place.</param>
    public bool Matches(string name, string connectorId, PrinterStatusWidget? printer, string? address) =>
        (ConnectorId is null || connectorId == ConnectorId)
        && MatchesStatus(printer)
        && (Search.Length == 0
            || name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || address?.Contains(Search, StringComparison.CurrentCultureIgnoreCase) == true);

    // A printer that has not reported yet matches, so a restored filter does not blank the page at startup.
    private bool MatchesStatus(PrinterStatusWidget? printer) =>
        Status is null || (printer is not null && (!printer.IsStateKnown || printer.State == Status));
}
