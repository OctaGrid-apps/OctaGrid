namespace OctaGrid.Extensions.Models;

/// <summary>
/// What the user can choose when starting a file: the plate to print and the connector's start options. The app shows
/// it before the print starts and sends the choices back with the start.
/// </summary>
/// <param name="FileName">The file, as the printer's listing names it.</param>
/// <param name="Plates">The plates the file can print, at least one. The app asks for a choice only when there are several.</param>
/// <param name="Options">
/// Start options the user can change, such as bed levelling. The app shows them as a form with their default values and
/// sends every value back by <see cref="SettingField.Key"/>.
/// </param>
public sealed record PrintStartPlan(
    string FileName,
    IReadOnlyList<PrintPlate> Plates,
    IReadOnlyList<SettingField> Options)
{
    /// <summary>
    /// Something the user should know when choosing spools, such as loaded spools the connector cannot print from. Null
    /// when there is nothing to say.
    /// </summary>
    public string? SpoolNotice { get; init; }
}

/// <summary>A plate of a file: one print job the file can start.</summary>
/// <param name="Number">The plate's number, from 1, as <see cref="PrintStartChoices.Plate"/> names it.</param>
/// <param name="Name">The plate's name, when the file has one.</param>
/// <param name="EstimatedTimeSeconds">How long the slicer expects the plate to print.</param>
/// <param name="FilamentWeightGrams">How much filament the slicer expects the plate to use.</param>
/// <param name="Filaments">The filaments the plate uses and where each one would come from; null when not known.</param>
/// <param name="Thumbnail">A picture of the plate.</param>
/// <param name="Problem">Why the plate cannot start now, written for the user; null when it can.</param>
public sealed record PrintPlate(
    int Number,
    string? Name = null,
    double? EstimatedTimeSeconds = null,
    double? FilamentWeightGrams = null,
    IReadOnlyList<PlateFilament>? Filaments = null,
    PrintThumbnail? Thumbnail = null,
    string? Problem = null)
{
    /// <summary>
    /// <see cref="Problem"/> is only that no loaded spool matches a filament, so the plate can start once the user has
    /// chosen a spool for each one (<see cref="PrintStartChoices.Spools"/>). Every filament then has a
    /// <see cref="PlateFilament.Number"/> of its own.
    /// </summary>
    public bool NeedsSpools { get; init; }
}

/// <summary>A filament a plate prints with.</summary>
/// <param name="Type">The filament type, such as "PLA".</param>
/// <param name="Color">The colour as six hex digits (RRGGBB), when known.</param>
/// <param name="Source">Where the printer would feed it from, such as "AMS A2" or "External spool"; null when nothing matches.</param>
public sealed record PlateFilament(string Type, string? Color = null, string? Source = null)
{
    /// <summary>
    /// The most characters each text of a filament may have. The filaments a start plan shows come back with the start
    /// (<see cref="PrintStartChoices.ShownFilaments"/>), and a start with a longer text is refused.
    /// </summary>
    public const int MaxTextLength = 1024;

    /// <summary>
    /// Something the user should know before starting that does not stop the start. A spool of another colour needs no
    /// warning: the app shows both colours. Null when there is nothing to say.
    /// </summary>
    public string? Warning { get; init; }

    /// <summary>
    /// The filament's number in the file, from 1, as <see cref="PrintStartChoices.Spools"/> names it. Null when the
    /// connector does not take chosen spools; the app then offers no choice for the filament.
    /// </summary>
    public int? Number { get; init; }

    /// <summary>The tool that prints the filament, by <see cref="PrinterTool.Id"/>; null on a printer with one nozzle.</summary>
    public string? ToolId { get; init; }

    /// <summary>
    /// The spool in <see cref="Source"/>, by <see cref="PrinterSpool.Id"/>; null when nothing matches, or when the printer
    /// reports nothing about the spool it would feed from.
    /// </summary>
    public string? SpoolId { get; init; }

    /// <summary>
    /// The colour of the spool in <see cref="Source"/> as six hex digits (RRGGBB), so that a start is refused when the spool
    /// was swapped for one of another colour; null when it is not known.
    /// </summary>
    public string? SpoolColor { get; init; }
}

/// <summary>A loaded spool the user chose for a filament, as it was when they chose it.</summary>
/// <param name="SpoolId">The spool, by <see cref="PrinterSpool.Id"/>.</param>
/// <param name="Type">The spool's <see cref="PrinterSpool.Type"/> as the user saw it; empty when it was not set.</param>
/// <param name="Color">The spool's <see cref="PrinterSpool.Color"/> as the user saw it.</param>
public sealed record SpoolChoice(string SpoolId, string Type, string? Color = null);

/// <summary>What the user chose when starting a file.</summary>
/// <param name="Plate">The plate to print, by <see cref="PrintPlate.Number"/>; null for the file's only plate.</param>
/// <param name="Options">The start options by <see cref="SettingField.Key"/>; options left out keep their defaults.</param>
public sealed record PrintStartChoices(int? Plate = null, IReadOnlyDictionary<string, string>? Options = null)
{
    /// <summary>
    /// The plate's filaments as the plan showed them to the user, so a connector can refuse a start that would now
    /// print from other spools. Null when the user was shown none.
    /// </summary>
    public IReadOnlyList<PlateFilament>? ShownFilaments { get; init; }

    /// <summary>
    /// The spool the user chose for each of the plate's filaments, by <see cref="PlateFilament.Number"/>. Null when they
    /// left the choice to the connector. A connector starts the print with exactly these spools or refuses the start. It can check them only
    /// against what the printer last reported: a spool swapped after that may still be printed from.
    /// </summary>
    public IReadOnlyDictionary<int, SpoolChoice>? Spools { get; init; }
}
