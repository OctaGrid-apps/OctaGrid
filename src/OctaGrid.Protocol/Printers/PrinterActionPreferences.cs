namespace OctaGrid.Protocol.Printers;

/// <summary>
/// What is saved about how a printer's actions are shown, for everyone, all read at the same moment. It can name actions
/// the printer does not offer now.
/// </summary>
/// <param name="Pins">What users pinned and unpinned, with the version of the printer it was read from.</param>
/// <param name="Hidden">The ids of the hidden actions.</param>
/// <param name="Overrides">What users changed about the printer's actions, one entry per changed action.</param>
public sealed record PrinterActionPreferences(
    PrinterActionPins Pins,
    IReadOnlyList<string> Hidden,
    IReadOnlyList<PrinterActionOverride> Overrides);
