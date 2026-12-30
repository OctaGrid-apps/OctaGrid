namespace OctaGrid.Client.Services;

/// <summary>
/// Shows printers' cameras in windows of their own, at most one per printer. A window stays open when the printer's page
/// closes. Each platform decides what a window is, such as a browser window for a client that runs in a browser. Called
/// on the UI thread.
/// </summary>
public interface ICameraWindows
{
    /// <summary>Raised on the UI thread when a printer's window opened or closed, whoever closed it.</summary>
    event EventHandler? Changed;

    bool IsAnyOpen { get; }

    bool IsOpen(Guid printerId);

    /// <summary>Opens the printer's window, or brings it to the front.</summary>
    void Open(Guid printerId, string printerName);

    /// <summary>Closes the printer's window. Does nothing when it has none.</summary>
    void Close(Guid printerId);
}
