namespace OctaGrid.Extensions.Models;

/// <summary>
/// A loaded spool the printer can feed from, such as an AMS tray, an external holder or an MMU gate. An empty slot is
/// not listed.
/// </summary>
/// <param name="Id">
/// Names the place the spool is in. Stable while the printer is configured the same way, compared ordinally and at most
/// 64 characters. The app sends it back when the user chooses the spool (<see cref="SpoolChoice.SpoolId"/>).
/// </param>
/// <param name="Type">
/// The filament type set for the spool, such as "PLA", at most 64 characters; empty when a spool is there but its type is
/// not set.
/// </param>
/// <param name="Color">The colour as six hex digits (RRGGBB); null when none is set.</param>
public sealed record PrinterSpool(string Id, string Type, string? Color = null)
{
    /// <summary>Where the spool is, written for the user, such as "AMS A2"; null to show the id.</summary>
    public string? Label { get; init; }

    /// <summary>
    /// Whether the spool is on a holder outside any feeder. The printer cannot change such a spool during a print, so the
    /// app offers it only for a filament that is the only one its tool prints.
    /// </summary>
    public bool IsExternal { get; init; }

    /// <summary>
    /// The tools the spool can feed, by <see cref="PrinterTool.Id"/>: null for any tool, empty for none, such as a feeder
    /// that is not connected to a nozzle.
    /// </summary>
    public IReadOnlyList<string>? ToolIds { get; init; }
}
