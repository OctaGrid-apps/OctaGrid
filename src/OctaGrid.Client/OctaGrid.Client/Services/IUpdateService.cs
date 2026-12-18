using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

public interface IUpdateService
{
    UpdateChannel Channel { get; }

    bool IsUpdateSupported { get; }

    /// <summary>
    /// Whether the app looks for an update by itself (<see cref="UpdateChecks" />). Development builds turn this off so
    /// repeated runs do not exhaust the GitHub API rate limit; the manual check in Settings still works.
    /// </summary>
    bool ChecksAutomatically => true;

    /// <summary>Whether the user can choose to receive pre-release updates as well as stable ones.</summary>
    bool SupportsPreReleaseUpdates => false;

    /// <summary>Whether the installed version is a pre-release. Until the user chooses, it decides whether pre-releases are offered.</summary>
    bool IsPreReleaseInstalled => false;

    /// <summary>
    /// Whether <see cref="DownloadAndApplyUpdateAsync" /> only downloads the update and leaves the app running. The update is
    /// then installed when the app closes, or right away by <see cref="RestartToApplyUpdateAsync" />.
    /// </summary>
    bool InstallsUpdateOnExit => false;

    Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken);

    Task DownloadAndApplyUpdateAsync(AppUpdateInfo updateInfo, Action<int>? progressCallback, CancellationToken cancellationToken);

    /// <summary>Closes the app, installs the downloaded update and starts the app again. Used when <see cref="InstallsUpdateOnExit" />.</summary>
    Task RestartToApplyUpdateAsync() => Task.CompletedTask;

    /// <summary>
    /// When a downloaded update waits to be installed on exit, arranges for that exit to install it silently and start
    /// the app again, hidden in the tray. Called when the window is hidden to the tray; only relevant when
    /// <see cref="InstallsUpdateOnExit" />.
    /// </summary>
    /// <returns>True when an update is waiting; the caller should then exit the app to install it.</returns>
    bool RestartInBackgroundOnExit() => false;

    Task OpenStoreListingAsync();
}
