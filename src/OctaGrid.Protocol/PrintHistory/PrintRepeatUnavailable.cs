using System.Text.Json.Serialization;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.PrintHistory;

/// <summary>Why a print cannot be repeated now (<see cref="PrintRepeatPlan.Unavailable"/>).</summary>
[JsonConverter(typeof(WireEnumConverter<PrintRepeatUnavailable>))]
public enum PrintRepeatUnavailable
{
    /// <summary>The printer that printed it has been deleted.</summary>
    PrinterDeleted,

    /// <summary>The printer, or its agent, cannot be reached.</summary>
    [WireFallback]
    PrinterOffline,

    /// <summary>The printer is preparing, printing or paused.</summary>
    PrinterBusy,

    /// <summary>The printer reports an error.</summary>
    PrinterError,

    /// <summary>
    /// The file is neither on the printer nor in the library, or only in the library and the user may not manage files.
    /// </summary>
    FileNotFound,

    /// <summary>The printer's connector cannot list the files on the printer, so the file cannot be found there.</summary>
    NoFileStorage,
}
