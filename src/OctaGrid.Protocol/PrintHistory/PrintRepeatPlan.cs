using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.PrintHistory;

/// <summary>
/// How a past print can be printed again on the printer that printed it. It only says where the file is; the client
/// sends a library file to the printer if needed, then opens the start dialog with <see cref="Choices"/>, and nothing
/// prints until the user confirms there.
/// </summary>
/// <param name="JobId">The print job to repeat.</param>
/// <param name="PrinterId">The printer that printed it; null when that printer has been deleted.</param>
/// <param name="Source">Where the file to print comes from; <see cref="PrintRepeatSource.None"/> when it cannot be repeated now.</param>
public sealed record PrintRepeatPlan(Guid JobId, Guid? PrinterId, PrintRepeatSource Source)
{
    /// <summary>
    /// The file to start on the printer: the printer's file, or the library file's name, which the file gets on the
    /// printer once sent. Null when <see cref="Source"/> is <see cref="PrintRepeatSource.None"/>.
    /// </summary>
    public string? FileName { get; init; }

    /// <summary>The library file to send to the printer first; set only for the library sources.</summary>
    public Guid? LibraryFileId { get; init; }

    /// <summary>
    /// Whether the printer has a file of the same name that sending <see cref="LibraryFileId"/> replaces: one that has
    /// changed since the print, or that could not be checked.
    /// </summary>
    public bool ReplacesPrinterFile { get; init; }

    /// <summary>The plate and start options of the print being repeated, to fill in the start dialog with.</summary>
    public PrintStartChoices Choices { get; init; } = new();

    /// <summary>Why the print cannot be repeated now; set only when <see cref="Source"/> is <see cref="PrintRepeatSource.None"/>.</summary>
    public PrintRepeatUnavailable? Unavailable { get; init; }
}
