using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using Velopack;
using Velopack.Sources;

namespace OctaGrid.Client.Desktop.Services;

/// <summary>
/// Updates an app installed by Velopack from the GitHub releases. Downloading an update does not interrupt anything.
/// The update is installed when the app exits, when the user hides the window to the tray (the app then restarts hidden
/// in the tray), or right away when the user chooses to restart.
/// </summary>
public sealed class VelopackUpdateService : IUpdateService
{
    private const string RepoUrl = "https://github.com/OctaGrid-apps/OctaGrid";

    // Reads what Velopack installed (version, install state) and installs a downloaded update. Checks and downloads use a
    // manager of their own, because whether they include pre-releases can change while the app runs.
    private readonly UpdateManager? _installed;

    private readonly ILogger<VelopackUpdateService> _logger;
    private readonly IAppSettingsStore _settings;
    private bool _exitHookAttached;
    private VelopackAsset? _pendingUpdate;
    private bool _restartAfterUpdate;
    private bool _restartInBackground;

    public VelopackUpdateService(IAppSettingsStore settings, ILogger<VelopackUpdateService>? logger = null)
    {
        _settings = settings;
        _logger = logger ?? NullLogger<VelopackUpdateService>.Instance;

        try
        {
            _installed = new UpdateManager(new GithubSource(RepoUrl, null, false));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the Velopack installation. Updates are disabled");
        }
    }

    public UpdateChannel Channel => UpdateChannel.Velopack;

    // A run from the IDE or a copied build folder is not installed by Velopack, so there is nothing to update. Velopack's
    // own portable zip is, and updates like an install.
    public bool ChecksAutomatically => IsUpdateSupported;

    public bool InstallsUpdateOnExit => true;

    // The version Velopack installed, not the assembly version: it is the version the update feed is compared with.
    public bool IsPreReleaseInstalled => _installed?.CurrentVersion?.IsPrerelease == true;

    public bool IsUpdateSupported => _installed?.IsInstalled == true;

    public bool SupportsPreReleaseUpdates => IsUpdateSupported;
    private string CurrentVersion => _installed?.CurrentVersion is { } version ? $"v{version.ToFullString()}" : Helper.GetAppVersion();
    private bool IncludePreReleases => _settings.ClientSettings.ReceivesPreReleaseUpdates(IsPreReleaseInstalled);

    public async Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        var currentVersion = CurrentVersion;
        if (!IsUpdateSupported)
        {
            _logger.LogInformation("Application is not installed via Velopack (portable or dev run). Updates disabled.");
            return new AppUpdateInfo(false, currentVersion, currentVersion, "Portable or dev run does not support auto-updates.", null);
        }

        var includePreReleases = IncludePreReleases;
        _logger.LogInformation(
            "Checking for Velopack updates (current version: {Version}, pre-releases: {IncludePreReleases})",
            currentVersion,
            includePreReleases);

        try
        {
            // Without AllowVersionDowngrade a newest release older than the installed one is no update: a user who turns
            // pre-releases off stays on their version until a newer stable one ships. Going back could meet a database
            // that a newer version already changed.
            var update = await CreateManager(includePreReleases).CheckForUpdatesAsync();
            if (update is null)
            {
                _logger.LogInformation("No Velopack update available");
                return new AppUpdateInfo(false, currentVersion, currentVersion, null, null);
            }

            var targetVersion = update.TargetFullRelease.Version.ToFullString();
            _logger.LogInformation("Velopack update available: {TargetVersion}", targetVersion);
            return new AppUpdateInfo(true, currentVersion, targetVersion, update.TargetFullRelease.NotesHTML, update);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to check for Velopack updates");
            throw;
        }
    }

    public async Task DownloadAndApplyUpdateAsync(AppUpdateInfo updateInfo, Action<int>? progressCallback, CancellationToken cancellationToken)
    {
        if (updateInfo.RawUpdate is not UpdateInfo veloUpdate)
        {
            throw new InvalidOperationException("No valid Velopack update info provided.");
        }

        var target = veloUpdate.TargetFullRelease;
        _logger.LogInformation("Downloading Velopack update {Version}", target.Version.ToFullString());
        await CreateManager(IncludePreReleases).DownloadUpdatesAsync(veloUpdate, progress => progressCallback?.Invoke(progress), cancellationToken);

        _pendingUpdate = target;
        AttachExitHook();
        _logger.LogInformation("Velopack update {Version} downloaded; it is installed when the app closes", target.Version.ToFullString());
    }

    public Task OpenStoreListingAsync() => Task.CompletedTask;

    public Task RestartToApplyUpdateAsync()
    {
        if (_pendingUpdate is null || _installed is null)
        {
            return Task.CompletedTask;
        }

        _logger.LogInformation("Restarting to install Velopack update {Version}", _pendingUpdate.Version.ToFullString());
        _restartAfterUpdate = true;

        // Closing through the lifetime shuts the app down cleanly (agent, database, logs); the exit hook then starts the
        // updater. Without a desktop lifetime there is no clean way out, so Velopack exits the process itself.
        if (_exitHookAttached && Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
        else
        {
            _installed.ApplyUpdatesAndRestart(_pendingUpdate);
        }

        return Task.CompletedTask;
    }

    public bool RestartInBackgroundOnExit()
    {
        if (_pendingUpdate is null || _installed is null || !_exitHookAttached)
        {
            return false;
        }

        _restartInBackground = true;
        return true;
    }

    private static UpdateManager CreateManager(bool includePreReleases) =>
        new(new GithubSource(RepoUrl, null, includePreReleases));

    private void AttachExitHook()
    {
        if (_exitHookAttached)
        {
            return;
        }

        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += OnAppExit;
            _exitHookAttached = true;
        }
        else
        {
            // Velopack installs a downloaded update the next time the app starts (VelopackApp auto-apply), so it is not lost.
            _logger.LogWarning("No desktop lifetime to watch; the update is installed the next time the app starts");
        }
    }

    private void OnAppExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_pendingUpdate is null || _installed is null)
        {
            return;
        }

        try
        {
            // The updater waits up to 60 seconds for this process to end, then installs. It shows its progress only for
            // a restart the user asked for. After an exit it does not start the app again; after a restart from the
            // tray it starts the app with --background, so the app comes back hidden in the tray.
            var restart = _restartAfterUpdate || _restartInBackground;
            string[]? restartArgs = _restartInBackground && !_restartAfterUpdate ? [StartupArguments.Background] : null;
            _installed.WaitExitThenApplyUpdates(_pendingUpdate, silent: !_restartAfterUpdate, restart: restart, restartArgs: restartArgs);
            _logger.LogInformation("Velopack will install update {Version} after the app exits", _pendingUpdate.Version.ToFullString());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not start the Velopack updater; the update is installed the next time the app starts");
        }
    }
}
