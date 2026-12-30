namespace OctaGrid.Client.Services;

/// <summary>
/// Shows each printer's camera in a window of its own, at most one per printer. A window stays open when the printer's
/// page closes. Each platform defines what a window is, such as a browser window for a client that runs in a browser.
/// Call it on the UI thread.
/// </summary>
public interface ICameraWindows
{
    /// <summary>Raised on the UI thread after a printer's window opens or closes, whoever closed it.</summary>
    event EventHandler? Changed;

    bool IsAnyOpen { get; }

    bool IsOpen(Guid printerId);

    /// <summary>Opens the printer's window, or brings it to the front.</summary>
    void Open(Guid printerId, string printerName);

    /// <summary>Closes the printer's window. Does nothing when it has none.</summary>
    void Close(Guid printerId);
}
