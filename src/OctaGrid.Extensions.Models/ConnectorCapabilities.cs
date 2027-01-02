using System.Text.Json.Serialization;

namespace OctaGrid.Extensions.Models;

/// <summary>
/// What a connector can do. Declared in the <see cref="ConnectorDescriptor"/> so a client can enable
/// or hide features without loading any connector code; the host verifies that the declaration
/// matches the interfaces the connector actually implements.
/// </summary>
[Flags]
[JsonConverter(typeof(WireEnumConverter<ConnectorCapabilities>))]
public enum ConnectorCapabilities
{
    /// <summary>Only telemetry: the connector reports the printer's state and nothing more.</summary>
    None = 0,

    /// <summary>Start, pause, resume and stop print jobs.</summary>
    PrintControl = 1,

    /// <summary>List, upload and delete files stored on the printer.</summary>
    Files = 2,

    /// <summary>Fetch a thumbnail for a file or the current print job.</summary>
    Thumbnails = 4,

    /// <summary>
    /// List and run the printer's actions, such as switching a light or running a macro. Each printer has its own list.
    /// </summary>
    Actions = 8,

    /// <summary>Find printers on the network.</summary>
    Discovery = 16,

    /// <summary>
    /// Report what the printer writes to its console (G-code responses, messages) so the user can read it. Read-only:
    /// sending commands to the printer is a separate capability, because it can do harm.
    /// </summary>
    Console = 32,

    /// <summary>
    /// Send a command (such as G-code) typed by the user to the printer and show what it answers in the console. This can
    /// change or stop what the printer is doing, so clients offer it only in Expert mode. A connector that declares it
    /// should also declare <see cref="Console"/>, so the user sees the answer.
    /// </summary>
    ConsoleCommands = 64,

    /// <summary>
    /// Copy a file stored on the printer to the user, unchanged. A connector that declares it should also declare
    /// <see cref="Files"/>, so the user can see which files there are.
    /// </summary>
    FileDownload = 128,

    /// <summary>
    /// Run the actions users write for a printer, which are lines of G-code. A connector that declares
    /// <see cref="ConsoleCommands"/> runs them through its console and need not declare this; declare it when the printer
    /// takes G-code but reports no console.
    /// </summary>
    UserActions = 256,

    /// <summary>
    /// Show the printer's camera. A connector declares it when any of its printers can have one; each printer then says
    /// whether it does.
    /// </summary>
    Camera = 512,

    /// <summary>Home the printer and move its axes by hand.</summary>
    Motion = 1024,

    /// <summary>Set the target temperatures of the printer's heaters.</summary>
    TemperatureControl = 2048,

    /// <summary>Extrude and retract filament by hand.</summary>
    Extrusion = 4096,

    /// <summary>Set the type and colour of the filament in a slot.</summary>
    FilamentEditing = 8192,
}
