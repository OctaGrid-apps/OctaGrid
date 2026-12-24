namespace OctaGrid.Protocol.Printers;

/// <summary>The actions a printer no longer offers for which something is still saved, as they were at one version of the printer.</summary>
/// <param name="PrinterVersion">
/// The version of the printer the actions were read from. Clearing them names it, so that nothing saved after the user
/// reviewed them is cleared.
/// </param>
/// <param name="Actions">The actions; empty when nothing is saved about a missing one.</param>
public sealed record MissingPrinterActions(long PrinterVersion, IReadOnlyList<MissingPrinterAction> Actions);
