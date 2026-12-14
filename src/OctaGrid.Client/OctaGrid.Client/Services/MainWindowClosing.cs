using Avalonia.Controls;

namespace OctaGrid.Client.Services;

/// <summary>What closing the main window does: hide it to the tray, or quit the app.</summary>
public static class MainWindowClosing
{
    /// <summary>
    /// Only the user closing the window hides it. The app's own closes (Exit from the tray, an update or a restart
    /// shutting the app down) and Windows signing out or shutting down quit, whatever the setting. Whether the close
    /// was programmatic says nothing here: the window draws its own caption buttons, and their X closes it from code.
    /// </summary>
    public static bool HidesToTray(bool closeToTray, bool exitRequested, WindowCloseReason reason) =>
        closeToTray && !exitRequested && reason == WindowCloseReason.WindowClosing;
}
