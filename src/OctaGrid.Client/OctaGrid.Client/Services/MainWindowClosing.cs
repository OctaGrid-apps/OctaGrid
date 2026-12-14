using Avalonia.Controls;

namespace OctaGrid.Client.Services;

/// <summary>What closing the main window does: hide it to the tray, or quit the app.</summary>
public static class MainWindowClosing
{
    /// <summary>
    /// Only the user closing the window hides it. The app's own closes (Exit from the tray, an update or a restart
    /// shutting the app down) and Windows signing out or shutting down quit, whatever the setting.
    /// </summary>
    public static bool HidesToTray(bool closeToTray, bool exitRequested, WindowCloseReason reason, bool isProgrammatic) =>
        closeToTray && !exitRequested && !isProgrammatic && reason == WindowCloseReason.WindowClosing;
}
