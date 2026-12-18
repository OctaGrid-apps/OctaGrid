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
    /// Shows the result of an update check and, when it found the app up to date, records when
    /// (<see cref="ClientSettings.LastUpToDateCheck" />), so every check holds off the automatic ones.
    /// </summary>
    public void ApplyUpdateCheck(AppUpdateInfo info)
    {
        AvailableUpdate = info;
        // Recorded here and not in a change handler of AvailableUpdate: a result equal to the last one changes nothing.
        if (!info.IsUpdateAvailable)
        {
            _settingsStore.Update(s => s with { LastUpToDateCheck = _time.GetUtcNow() });
        }
    }

    partial void OnSelectedWorkspaceChanged(Workspace? value)
    {
        if (value is not null)
        {
            _logger.LogInformation("Active workspace changed to '{WorkspaceName}' ({WorkspaceId})", value.Name, value.Id);
            _settingsStore.Update(s => s with { DefaultWorkspace = value.Id });
        }
    }
}
