using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;

namespace OctaGrid.Client.Services;

/// <summary>
/// Looks for an app update while the app runs, since it may run for weeks: <see cref="Interval" /> after the last check
/// that found the app up to date, and <see cref="RetryDelay" /> after a check that failed; none while an update is on
/// offer. The time of the last up-to-date check is kept in the settings (<see cref="ClientSettings.LastUpToDateCheck" />),
/// so a restart does not check again before it is due.
/// </summary>
public sealed class UpdateChecks : IClientRuntime
{
    /// <summary>How long a check that found the app up to date holds.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>How long to wait after a check failed, such as while the computer is offline.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromHours(1);

    // The longest single wait. A timer may not count the time the computer slept, and the clock may be changed; looking
    // at the wall clock again this often keeps a check from being late by more than this.
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    private readonly ApplicationState _appState;
    private readonly Func<Func<Task>, Task> _onUiThread;
    private readonly ILogger<UpdateChecks> _logger;
    private readonly IAppSettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly IUpdateService _updateService;

    public UpdateChecks(
        IUpdateService updateService,
        ApplicationState appState,
        IAppSettingsStore settings,
        TimeProvider? time = null,
        ILogger<UpdateChecks>? logger = null,
        Func<Func<Task>, Task>? onUiThread = null)
    {
        _onUiThread = onUiThread ?? (work => Dispatcher.UIThread.InvokeAsync(work));
        _updateService = updateService;
        _appState = appState;
        _settings = settings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<UpdateChecks>.Instance;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_updateService.ChecksAutomatically)
        {
            _logger.LogDebug("Automatic update checks are off for this build");
            return;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dueIn = DueIn();
            if (dueIn > TimeSpan.Zero)
            {
                await Task.Delay(dueIn < LongestWait ? dueIn : LongestWait, _time, cancellationToken);
                continue;
            }

            if (!await CheckAsync(cancellationToken))
            {
                await Task.Delay(RetryDelay, _time, cancellationToken);
            }
        }
    }

    private async Task ApplyAsync(AppUpdateInfo info, bool preReleases, CancellationToken cancellationToken)
    {
        // Settings may have offered an update while this check ran, and the user may be downloading it; and a result
        // looked up for a pre-release choice the user has since changed is not one they asked for.
        if (_appState.IsUpdateAvailable || ReceivesPreReleases() != preReleases)
        {
            _logger.LogDebug("Update check result dropped: the offer or the pre-release choice changed while it ran");
            return;
        }

        await _appState.ApplyUpdateCheckAsync(info, cancellationToken);
        if (info.IsUpdateAvailable)
        {
            _logger.LogInformation("Version {TargetVersion} is available", info.TargetVersion);
        }
        else
        {
            _logger.LogDebug("The app is up to date ({CurrentVersion})", info.CurrentVersion);
        }
    }

    private bool ReceivesPreReleases() => _settings.ClientSettings.ReceivesPreReleaseUpdates(_updateService.IsPreReleaseInstalled);

    private TimeSpan DueIn()
    {
        // The update on offer stays until the user installs it; a newer one is found after the restart that installs it.
        if (_appState.IsUpdateAvailable)
        {
            return LongestWait;
        }

        var now = _time.GetUtcNow();
        // A check recorded in the future means the clock was turned back; the record says nothing then.
        if (_settings.ClientSettings.LastUpToDateCheck is not { } last || last > now)
        {
            return TimeSpan.Zero;
        }

        return last + Interval - now;
    }

    private async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogInformation("Checking for updates");
            var preReleases = ReceivesPreReleases();
            // Velopack's check takes no token; without WaitAsync a slow check would hold up closing the app for as long
            // as ClientRuntimeHost waits for its runtimes. The abandoned check only reads, so leaving it is harmless.
            var info = await _updateService.CheckForUpdatesAsync(cancellationToken).WaitAsync(cancellationToken);
            // On the UI thread, which views bind on and where Settings changes the offer, so nothing changes it in between.
            await _onUiThread(() => ApplyAsync(info, preReleases, cancellationToken));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not check for updates; trying again in {RetryDelay}", RetryDelay);
            return false;
        }
    }
}
