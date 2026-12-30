using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.Models;

public partial class ApplicationState : ObservableObject
{
    private readonly ILogger<ApplicationState> _logger;
    private readonly IAppSettingsStore _settingsStore;
    private readonly TimeProvider _time;

    public ApplicationState(IAppSettingsStore settingsStore, ILogger<ApplicationState>? logger = null, TimeProvider? time = null)
    {
        _settingsStore = settingsStore;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ApplicationState>.Instance;
    }

    public ClientMode ActiveClientMode => _settingsStore.StartupSettings.Mode;

    [ObservableProperty]
    public partial Workspace? SelectedWorkspace { get; set; }

    /// <summary>True while the main window is hidden or minimized. Changed on the UI thread.</summary>
    [ObservableProperty]
    public partial bool IsInBackground { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable))]
    public partial AppUpdateInfo? AvailableUpdate { get; set; }

    public bool IsUpdateAvailable => AvailableUpdate is { IsUpdateAvailable: true };

    public Guid GetWorkspaceId()
    {
        if (SelectedWorkspace?.Id is null)
        {
            throw new InvalidOperationException("No workspace selected.");
        }
        return SelectedWorkspace.Id;
    }

    /// <summary>
    /// Shows the result of an update check. When it found the app up to date it records when
    /// (<see cref="ClientSettings.LastUpToDateCheck" />), so every check holds off the automatic ones; when it found an
    /// update it forgets that time, so the next start checks again and offers the update.
    /// </summary>
    public async Task ApplyUpdateCheckAsync(AppUpdateInfo info, CancellationToken cancellationToken)
    {
        if (Equals(AvailableUpdate, info))
        {
            // Setting an equal result raises nothing, but what shows the result must still hear of it: Settings
            // replaces a failure message from an earlier check.
            OnPropertyChanged(nameof(AvailableUpdate));
        }
        else
        {
            AvailableUpdate = info;
        }

        try
        {
            await _settingsStore.UpdateAsync(
                s => s with { LastUpToDateCheck = info.IsUpdateAvailable ? null : _time.GetUtcNow() },
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The check itself succeeded and its result is shown; without the record the next one only comes sooner.
            _logger.LogWarning(ex, "Could not record the time of the update check");
        }
    }

    partial void OnSelectedWorkspaceChanged(Workspace? value)
    {
        if (value is not null)
        {
            _logger.LogInformation("Active workspace changed to '{WorkspaceName}' ({WorkspaceId})", value.Name, value.Id);
            _settingsStore.StartUpdate(s => s with { DefaultWorkspace = value.Id }, _logger);
        }
    }
}
