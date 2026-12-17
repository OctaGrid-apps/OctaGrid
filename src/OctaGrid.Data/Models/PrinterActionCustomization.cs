using OctaGrid.Extensions.Models;

namespace OctaGrid.Data.Models;

/// <summary>
/// What users changed about one of a printer's actions; a null value keeps the connector's. Stored with the printer.
/// <paramref name="Revision"/> is the action's revision the change was made for.
/// </summary>
public sealed record PrinterActionCustomization(
    string ActionId,
    string? Name,
    string? Description,
    string? Icon,
    string? Color,
    PrinterActionDanger? Danger,
    List<UniversalPrinterState>? AvailableStates,
    string? Revision = null);
