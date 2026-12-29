using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>What the print history needs to print a past print again; without it, no print offers Repeat.</summary>
public sealed class PrintRepeatServices
{
    public PrintRepeatServices(IPrinterCommandsClient printerCommands, ILibraryClient library, INotificationService notifications, PrinterWatcher? watcher = null)
    {
        PrinterCommands = printerCommands;
        Library = library;
        Notifications = notifications;
        Watcher = watcher;
    }

    public IPrinterCommandsClient PrinterCommands { get; }

    public ILibraryClient Library { get; }

    public INotificationService Notifications { get; }

    /// <summary>Brings the printer's telemetry to the start dialog, for a printer nothing else shows.</summary>
    public PrinterWatcher? Watcher { get; }
}
