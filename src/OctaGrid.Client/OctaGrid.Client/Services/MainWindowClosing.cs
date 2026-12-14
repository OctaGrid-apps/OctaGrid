using Avalonia.Controls;

namespace OctaGrid.Client.Services;

/// <summary>What closing the main window does.</summary>
public enum MainWindowCloseAction
{
    /// <summary>Let the window close.</summary>
    Close,

    /// <summary>Hide the window; the app keeps running in the tray.</summary>
    HideToTray,

    /// <summary>Hold the close, stop the runtimes, then shut the app down.</summary>
    ExitFirst
}

/// <summary>What closing the main window does: hide it to the tray, or quit the app.</summary>
public static class MainWindowClosing
{
    /// <summary>
    /// Only the user closing the window hides it. The app's own closes (Exit from the tray, an update or a restart
    /// shutting the app down) quit, whatever the setting. Whether the close was programmatic says nothing here: the
    /// window draws its own caption buttons, and their X closes it from code. While Windows ends the session the close
    /// is never held: Windows would report that OctaGrid prevents it.
    /// </summary>
    public static MainWindowCloseAction Decide(
        bool closeToTray, bool exitRequested, bool stopped, bool sessionEnding, WindowCloseReason reason)
    {
        if (stopped || sessionEnding || reason == WindowCloseReason.OSShutdown)
        {
            return MainWindowCloseAction.Close;
        }

        return closeToTray && !exitRequested && reason == WindowCloseReason.WindowClosing
            ? MainWindowCloseAction.HideToTray
            : MainWindowCloseAction.ExitFirst;
    }
}
