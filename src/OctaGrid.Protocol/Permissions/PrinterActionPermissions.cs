using OctaGrid.Extensions.Models;

namespace OctaGrid.Protocol.Permissions;

/// <summary>
/// The permission running a printer action needs, by how dangerous it is. A dangerous action can do as much harm as a
/// typed G-code command, so it needs the same permission. The backend enforces it; a client uses it only to hide what
/// the user may not run.
/// </summary>
public static class PrinterActionPermissions
{
    /// <summary>The permission an action of this danger needs.</summary>
    /// <param name="danger">How dangerous the action is.</param>
    /// <returns><see cref="Permission.SendCommands"/> for <see cref="PrinterActionDanger.High"/>, otherwise <see cref="Permission.ControlPrint"/>.</returns>
    public static Permission For(PrinterActionDanger danger) =>
        danger >= PrinterActionDanger.High ? Permission.SendCommands : Permission.ControlPrint;
}
