using OctaGrid.Extensions.Models;
using OctaGrid.Protocol.Permissions;

namespace OctaGrid.Application.Authorization;

/// <summary>
/// The permission running a printer action needs, by how dangerous it is. A dangerous action can do as much harm as a
/// typed G-code command, so it needs the same permission.
/// </summary>
public static class PrinterActionPermissions
{
    /// <summary>The permission an action of this danger needs.</summary>
    public static Permission For(PrinterActionDanger danger) =>
        danger >= PrinterActionDanger.High ? Permission.SendCommands : Permission.ControlPrint;
}
