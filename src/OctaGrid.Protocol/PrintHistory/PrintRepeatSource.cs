using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Where the file of a print being repeated comes from (<see cref="PrintRepeatPlan"/>).</summary>
[JsonConverter(typeof(WireEnumConverter<PrintRepeatSource>))]
public enum PrintRepeatSource
{
    /// <summary>The print cannot be repeated now; <see cref="PrintRepeatPlan.Unavailable"/> says why.</summary>
    [WireFallback]
    None,

    /// <summary>The printer still has the file, with the size and time it had when it was printed.</summary>
    Printer,

    /// <summary>
    /// The printer has a file of that name, but with another size or time than when it was printed, or the print did
    /// not record them: it may not be the same file. The user is warned.
    /// </summary>
    ChangedOnPrinter,

    /// <summary>The library file the print was sent from.</summary>
    LibraryFile,

    /// <summary>A library file with the same content as the one the print was sent from.</summary>
    SameContentInLibrary,

    /// <summary>A library file with only the same name: a suggestion the user has to confirm.</summary>
    SameNameInLibrary,
}
