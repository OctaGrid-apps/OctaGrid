namespace OctaGrid.Client.ViewModels;

/// <summary>Asks for the print history page, showing only one printer's prints.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="PrinterName">Its name, for the filter while the page has not listed the printers yet.</param>
public sealed record ShowPrintHistoryRequested(Guid PrinterId, string PrinterName);
