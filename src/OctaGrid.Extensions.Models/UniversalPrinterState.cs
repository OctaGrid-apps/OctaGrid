using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// What a printer is doing, in the same terms for every connector. Each connector maps its printer's own states to
/// these. The values are stored and sent over the wire, so they never change; new ones are added at the end.
/// </summary>
[JsonConverter(typeof(WireEnumConverter<UniversalPrinterState>))]
public enum UniversalPrinterState
{
    /// <summary>The printer is disconnected or cannot be reached.</summary>
    [Display(Name = "Offline", Description = "Printer is disconnected or unreachable")]
    [WireFallback]
    Offline = 0,

    /// <summary>Connected and ready for a job.</summary>
    [Display(Name = "Idle", Description = "Connected and ready to receive jobs")]
    Idle = 1,

    /// <summary>Getting ready to print: heating, homing or calibrating the bed.</summary>
    [Display(Name = "Preparing", Description = "Heating, homing, or running bed calibration")]
    Preparing = 2,

    /// <summary>A print is running.</summary>
    [Display(Name = "Printing", Description = "Active print in progress")]
    Printing = 3,

    /// <summary>A print is paused, by the user or by the printer (for example when the filament runs out).</summary>
    [Display(Name = "Paused", Description = "Print paused by user or filament runout")]
    Paused = 4,

    /// <summary>The job was cancelled before it finished; the printer is ready.</summary>
    [Display(Name = "Cancelled", Description = "Job was cancelled before it finished; printer is ready")]
    Cancelled = 5,

    /// <summary>The job finished; the printer is ready.</summary>
    [Display(Name = "Completed", Description = "Job finished successfully; printer is ready")]
    Completed = 6,

    /// <summary>
    /// The printer itself is faulted (for example a Klipper shutdown or a thermal runaway). A job that merely ended
    /// badly is <see cref="Failed"/>.
    /// </summary>
    [Display(Name = "Error", Description = "Thermal runaway, min/max temp fault, or crash")]
    Error = 7,

    /// <summary>The job ended with an error (for example a G-code error), but the printer itself is fine.</summary>
    [Display(Name = "Failed", Description = "Job ended with an error; printer is ready")]
    Failed = 8,

    /// <summary>
    /// The host is making its first connection to the printer, and nothing is known about it yet. A connector also
    /// reports it while it is connected but the printer has not said what it is doing. One that tried and failed
    /// reports <see cref="Offline"/> instead, so this never hides a printer that cannot be reached.
    /// </summary>
    [Display(Name = "Connecting", Description = "Connecting to the printer; its state is not known yet")]
    Connecting = 9
}
