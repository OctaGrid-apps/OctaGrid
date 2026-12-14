using Avalonia.Controls;

namespace OctaGrid.Client.Services;

/// <summary>What to do when the main window is about to close.</summary>
public enum MainWindowCloseAction
{
    /// <summary>Let the window close.</summary>
    Close,

    /// <summary>
    /// Cancel the close and hide the window. The app keeps running, with its icon in the notification area.
    /// </summary>
    HideToTray,

    /// <summary>
    /// Cancel the close, stop the client runtimes (which ends the printer sessions), then shut the app down.
    /// </summary>
    ExitFirst
}

/// <summary>Decides what closing the main window does.</summary>
public static class MainWindowClosing
{
    /// <summary>Decides what to do when the main window is about to close.</summary>
    /// <remarks>
    /// The window is hidden to the tray only when the user closes it and the Close to the system tray setting is on.
    /// The X button in the window's title bar counts as the user closing it: Avalonia reports it as
    /// <see cref="WindowCloseReason.WindowClosing" />, like Alt+F4. Every other close quits the app: Exit in the tray
    /// menu, an update or a restart.
    /// <para>
    /// When Windows signs out or shuts down, the close is never cancelled. Windows treats a cancelled close as the app
    /// refusing to end the session and lists OctaGrid as blocking the sign-out.
    /// </para>
    /// </remarks>
    /// <param name="closeToTray">The Close to the system tray setting.</param>
    /// <param name="exitRequested">Whether the app is already exiting, for example after Exit in the tray menu.</param>
    /// <param name="stopped">Whether the client runtimes have stopped, so there is nothing left to wait for.</param>
    /// <param name="sessionEnding">Whether Windows is signing out or shutting down.</param>
    /// <param name="reason">Why Avalonia is closing the window.</param>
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
