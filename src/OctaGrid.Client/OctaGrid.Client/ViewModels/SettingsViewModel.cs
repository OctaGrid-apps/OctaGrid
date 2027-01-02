using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

public partial class SettingsViewModel : ViewModelBase, IDialogParticipant
{
    private readonly IAppSettingsStore _appSettings;
    private readonly IBackdropCapabilities _backdropCapabilities;
    private readonly ApplicationState _appState;
    private readonly AgentDirectory? _agentDirectory;
    private readonly IExtensionsClient? _extensionsClient;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogsFolderLauncher? _logsFolder;
    private readonly INotificationService? _notifications;
    private readonly IReleaseNotesViewer? _releaseNotes;
    private readonly IAppRestarter? _restarter;
    private readonly IUpdateService _updateService;
    private readonly IStartupLaunch _startupLaunch;

    // Set while the question that turns the mode on is open. ClientSettings does not hold that request yet, so a save
    // that ends meanwhile leaves the switch alone and the answer decides it.
    private bool _askingExpertMode;
    private bool _askingDeveloperMode;

    private int _preReleaseSaves;

    public SettingsViewModel(
        IAppSettingsStore appSettingsStore,
        ApplicationState appState,
        IUpdateService? updateService = null,
        ILogger<SettingsViewModel>? logger = null,
        IExtensionsClient? extensionsClient = null,
        INotificationService? notifications = null,
        ILoggerFactory? loggerFactory = null,
        IBackdropCapabilities? backdropCapabilities = null,
        AgentDirectory? agentDirectory = null,
        ILogsFolderLauncher? logsFolder = null,
        IReleaseNotesViewer? releaseNotes = null,
        IAppRestarter? restarter = null,
        IStartupLaunch? startupLaunch = null,
        SlicerSettingsViewModel? slicers = null)
    {
        Slicers = slicers;
        _startupLaunch = startupLaunch ?? new NullStartupLaunch();
        _appSettings = appSettingsStore;
        _backdropCapabilities = backdropCapabilities ?? new NullBackdropCapabilities();
        _appState = appState;
        _updateService = updateService ?? new NullUpdateService();
        _extensionsClient = extensionsClient;
        _agentDirectory = agentDirectory;
        _notifications = notifications;
        _logsFolder = logsFolder;
        _releaseNotes = releaseNotes;
        _restarter = restarter;
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _logger = logger ?? NullLogger<SettingsViewModel>.Instance;

        _appState.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ApplicationState.AvailableUpdate))
            {
                ApplyUpdateInfo(_appState.AvailableUpdate);
            }
        };

        if (_appState.AvailableUpdate is not null)
        {
            ApplyUpdateInfo(_appState.AvailableUpdate);
        }

        AppClientModes.Add(new Option<ClientMode>(nameof(ClientMode.Local), ClientMode.Local));
        AppClientModes.Add(new Option<ClientMode>(nameof(ClientMode.Remote), ClientMode.Remote));

        AppElementThemes.Add(new Option<ElementTheme>(nameof(ElementTheme.Default), ElementTheme.Default));
        AppElementThemes.Add(new Option<ElementTheme>(nameof(ElementTheme.Dark), ElementTheme.Dark));
        AppElementThemes.Add(new Option<ElementTheme>(nameof(ElementTheme.Light), ElementTheme.Light));
    }

    public ObservableCollection<Option<ClientMode>> AppClientModes { get; set; } = [];

    public ObservableCollection<Option<ElementTheme>> AppElementThemes { get; set; } = [];

    /// <summary>Receiving files from slicers; null where this client cannot.</summary>
    public SlicerSettingsViewModel? Slicers { get; }

    public string AppVersion { get; } = Helper.GetAppVersion();

    [ObservableProperty]
    public partial bool AskClientModeOnAppStart { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(ShowApplyButton))]
    [NotifyPropertyChangedFor(nameof(ShowCheckButton))]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesDescription))]
    [NotifyPropertyChangedFor(nameof(CanApplyUpdate))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    [NotifyPropertyChangedFor(nameof(UpdateActionText))]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    [NotifyCanExecuteChangedFor(nameof(ShowReleaseNotesCommand))]
    public partial AppUpdateInfo? AvailableUpdate { get; set; }

    // An update found while the pre-release choice is saving is downloaded only once that choice is kept: a failed save
    // takes the offer back, and a downloaded update would be installed on exit whatever the choice.
    public bool CanApplyUpdate => HasAvailableUpdate && !IsUpdating && _preReleaseSaves == 0;

    /// <summary>
    /// The download can be cancelled until it finishes; after that the update is installed and the app restarts.
    /// The Microsoft Store shows its own dialog, which this app cannot cancel.
    /// </summary>
    public bool CanCancelUpdate => IsUpdating && UpdateProgress < 100 && _updateService.Channel != UpdateChannel.MicrosoftStore;

    // Once an update is downloaded, a new check would only offer the same version again.
    public bool CanCheckForUpdates => !IsCheckingForUpdates && !IsUpdating && UpdateStatus != UpdateStatus.ReadyToRestart;

    /// <summary>
    /// The pre-release choice cannot change during a download, nor once an update is downloaded: that update is installed
    /// when the app closes whatever the choice, and changing it would suggest otherwise.
    /// </summary>
    public bool CanChangePreReleaseUpdates => !IsUpdating && UpdateStatus != UpdateStatus.ReadyToRestart;

    /// <summary>Whether the update channel offers pre-releases at all (Velopack does; the Microsoft Store does not).</summary>
    public bool ShowPreReleaseUpdates => _updateService.SupportsPreReleaseUpdates;

    /// <summary>Whether updates include pre-release versions. See <see cref="OnReceivePreReleaseUpdatesChanged" />.</summary>
    [ObservableProperty]
    public partial bool ReceivePreReleaseUpdates { get; set; }

    /// <summary>The transparency toggle is only offered where the platform has a backdrop effect (Mica on Windows 11).</summary>
    public bool IsTransparencySupported => _backdropCapabilities.IsTransparencySupported;

    /// <summary>Whether this client can manage extensions at all.</summary>
    public bool CanManageExtensions => _extensionsClient is not null && _agentDirectory is not null;

    [ObservableProperty]
    public partial string ExtensionsSummary { get; set; } = "Add support for more printers";

    public bool HasAvailableUpdate => AvailableUpdate is { IsUpdateAvailable: true };

    public bool HasReleaseNotes => HasAvailableUpdate && !string.IsNullOrWhiteSpace(AvailableUpdate?.ReleaseNotes);

    public string InfoVersion { get; } = Helper.GetInfoVersion();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(IsUpdateBusy))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    public partial bool IsCheckingForUpdates { get; set; }

    public bool IsClientModeApplied => IsAppClientModeApplied();

    /// <summary>The progress is not known: while checking, and before the download reports its first percentage.</summary>
    public bool IsProgressIndeterminate => IsCheckingForUpdates || (IsUpdating && UpdateProgress <= 0);

    public bool IsRemoteMode => _appSettings.StartupSettings.Mode == ClientMode.Remote;

    /// <summary>A check or a download is under way, so the card shows a progress bar.</summary>
    public bool IsUpdateBusy => IsCheckingForUpdates || IsUpdating;

    /// <summary>Whether the Updates card is open. It opens by itself when an update starts, so its progress is visible.</summary>
    [ObservableProperty]
    public partial bool IsUpdatePanelExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyUpdate))]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCancelUpdate))]
    [NotifyPropertyChangedFor(nameof(ShowApplyButton))]
    [NotifyPropertyChangedFor(nameof(ShowCheckButton))]
    [NotifyPropertyChangedFor(nameof(IsUpdateBusy))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyPropertyChangedFor(nameof(CanChangePreReleaseUpdates))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyUpdateCommand))]
    public partial bool IsUpdating { get; set; }

    public string ReleaseNotesDescription => $"What's new in version {AvailableUpdate?.TargetVersion}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClientModeApplied))]
    public partial Option<ClientMode>? SelectedAppClientMode { get; set; }

    [ObservableProperty]
    public partial Option<ElementTheme>? SelectedAppElementTheme { get; set; }

    [ObservableProperty]
    public partial bool TransparencyEffects { get; set; } = true;

    /// <summary>Whether this install can start at sign-in; a development build or a portable copy cannot.</summary>
    public bool IsLaunchAtStartupSupported => _startupLaunch.IsSupported;

    /// <summary>Whether OctaGrid starts at sign-in. Saved and applied at once; see <see cref="ApplyLaunchAtStartupAsync" />.</summary>
    [ObservableProperty]
    public partial bool LaunchAtStartup { get; set; } = true;

    /// <summary>
    /// Explains why Windows will not do what the switch says (turned off in Windows, or a policy), or null when it
    /// will.
    /// </summary>
    [ObservableProperty]
    public partial string? LaunchAtStartupNote { get; private set; }

    /// <summary>Whether closing the window leaves OctaGrid running in the tray. Saved at once.</summary>
    [ObservableProperty]
    public partial bool CloseToTray { get; set; } = true;

    /// <summary>Whether Expert mode is on. Turning it on asks first; see <see cref="OnIsExpertModeChanged" />.</summary>
    [ObservableProperty]
    public partial bool IsExpertMode { get; set; }

    /// <summary>Whether Developer mode is on. Turning it on asks first; see <see cref="OnIsDeveloperModeChanged" />.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDebugLogging))]
    public partial bool IsDeveloperMode { get; set; }

    // The saved setting, not the switch: the switch is already on while the question is still open.
    public bool ShowDebugLogging => _appSettings.ClientSettings.IsDeveloperMode;

    /// <summary>Whether the log includes Debug messages. Offered only in Developer mode.</summary>
    [ObservableProperty]
    public partial bool IsDebugLogging { get; set; }

    // The collapsed Updates card has room for one button next to its title. Which one depends on what is going on, so
    // the buttons never crowd each other: Update (an update is waiting), Cancel (it is downloading), Check (nothing yet).
    public bool ShowApplyButton => HasAvailableUpdate && !IsUpdating;

    public bool ShowCheckButton => !HasAvailableUpdate && !IsUpdating;

    public string UpdateActionText => _updateService.Channel == UpdateChannel.MicrosoftStore
        ? "Update"
        : UpdateStatus == UpdateStatus.ReadyToRestart
            ? "Restart to apply"
            : _updateService.InstallsUpdateOnExit ? "Download update" : "Update and restart";

    public string UpdateChannelName => _updateService.Channel switch
    {
        UpdateChannel.MicrosoftStore => "Microsoft Store",
        UpdateChannel.Velopack => "Velopack",
        _ => "Manual"
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelUpdate))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    public partial int UpdateProgress { get; set; }

    /// <summary>Explains the restart behavior next to the update button.</summary>
    public string UpdateRestartNotice => _updateService.Channel == UpdateChannel.MicrosoftStore
        ? "The update is installed by Microsoft Store."
        : _updateService.InstallsUpdateOnExit
            ? "OctaGrid keeps running while the update downloads. It is installed when you close or exit OctaGrid, or right away if you restart."
            : "OctaGrid will close and restart automatically to finish the update. Save your work first.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateActionText))]
    [NotifyPropertyChangedFor(nameof(CanChangePreReleaseUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    public partial UpdateStatus UpdateStatus { get; set; } = UpdateStatus.Idle;

    [ObservableProperty]
    public partial string UpdateStatusText { get; set; } = "Check for updates";

    /// <summary>Whether this host can show its log files.</summary>
    public bool CanOpenLogsFolder => _logsFolder is not null;

    [RelayCommand(CanExecute = nameof(CanOpenLogsFolder))]
    private async Task OpenLogsFolder(CancellationToken cancellationToken)
    {
        try
        {
            await _logsFolder!.OpenAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to open the logs folder");
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplyUpdate), IncludeCancelCommand = true)]
    private async Task ApplyUpdate(CancellationToken cancellationToken)
    {
        if (AvailableUpdate is not { IsUpdateAvailable: true } || IsUpdating)
        {
            return;
        }

        var installsOnExit = _updateService.InstallsUpdateOnExit;
        if (installsOnExit && UpdateStatus == UpdateStatus.ReadyToRestart)
        {
            try
            {
                await _updateService.RestartToApplyUpdateAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to restart to install the update");
                UpdateStatusText = $"Could not restart: {ex.Message}. The update is installed when you close or exit OctaGrid";
            }

            return;
        }

        try
        {
            IsUpdating = true;
            UpdateStatus = UpdateStatus.Downloading;
            UpdateProgress = 0;
            UpdateStatusText = _updateService.Channel == UpdateChannel.MicrosoftStore
                ? "Launching Microsoft Store update..."
                : "Downloading update...";

            await _updateService.DownloadAndApplyUpdateAsync(AvailableUpdate, progress =>
            {
                UpdateProgress = progress;
                UpdateStatusText = progress < 100
                    ? $"Downloading update... {progress}%"
                    : installsOnExit ? "Finishing the download..." : "Installing and restarting...";
            }, cancellationToken);

            UpdateStatus = UpdateStatus.ReadyToRestart;
            if (installsOnExit)
            {
                UpdateStatusText = $"Version {AvailableUpdate.TargetVersion} is ready. It is installed when you close or exit OctaGrid";
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Update download cancelled by the user");
            UpdateProgress = 0;
            UpdateStatus = UpdateStatus.UpdateAvailable;
            UpdateStatusText = $"Update cancelled. Version {AvailableUpdate?.TargetVersion} is still available";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to download and apply update");
            UpdateStatus = UpdateStatus.Failed;
            UpdateStatusText = $"Update failed: {ex.Message}";
        }
        finally
        {
            IsUpdating = false;
        }
    }

    private void ApplyUpdateInfo(AppUpdateInfo? info)
    {
        AvailableUpdate = info;
        if (info is { IsUpdateAvailable: true })
        {
            UpdateStatus = UpdateStatus.UpdateAvailable;
            UpdateStatusText = $"Version {info.TargetVersion} is available";
        }
        else if (info is not null)
        {
            UpdateStatus = UpdateStatus.UpToDate;
            UpdateStatusText = $"OctaGrid is up to date ({info.CurrentVersion})";
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdates(CancellationToken cancellationToken)
    {
        if (IsCheckingForUpdates || IsUpdating)
        {
            return;
        }

        IsCheckingForUpdates = true;
        UpdateStatus = UpdateStatus.Checking;
        UpdateStatusText = "Checking for updates...";

        try
        {
            AppUpdateInfo info;
            bool preReleases;
            // The pre-release choice can change while a check runs, and the check that change asks for cannot start
            // while this one does: look again until a result matches the choice the switch shows.
            do
            {
                preReleases = ReceivesPreReleases();
                info = await _updateService.CheckForUpdatesAsync(cancellationToken);
            }
            while (ReceivesPreReleases() != preReleases);

            // Settings shows the result from ApplicationState's change notification: by the time this returns, an
            // automatic check may have reported a newer one.
            await _appState.ApplyUpdateCheckAsync(info, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to check for updates");
            UpdateStatus = UpdateStatus.Failed;
            UpdateStatusText = "Failed to check for updates";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private bool IsAppClientModeApplied()
    {
        var cs = _appSettings.ClientSettings;
        var currentSelection = SelectedAppClientMode?.Value ?? cs.Mode;
        var startupMode = _appSettings.StartupSettings.Mode;
        return startupMode != ClientMode.Undefined && startupMode != currentSelection;
    }

    [RelayCommand]
    private async Task LoadData(CancellationToken cancellationToken)
    {
        var currentMode = _appSettings.ClientSettings.Mode != ClientMode.Undefined
            ? _appSettings.ClientSettings.Mode
            : _appSettings.StartupSettings.Mode != ClientMode.Undefined
                ? _appSettings.StartupSettings.Mode
                : ClientMode.Local;

        SelectedAppClientMode = AppClientModes.FirstOrDefault(x => x.Value == currentMode) ?? AppClientModes.First();
        SelectedAppElementTheme = AppElementThemes.FirstOrDefault(x => x.Value == _appSettings.ClientSettings.ElementTheme) ?? AppElementThemes.First();
        TransparencyEffects = _appSettings.ClientSettings.TransparencyEffects;
        CloseToTray = _appSettings.ClientSettings.CloseToTray;
        LaunchAtStartup = _appSettings.ClientSettings.LaunchAtStartup;
        await ApplyLaunchAtStartupAsync(LaunchAtStartup, cancellationToken);
        Slicers?.Load();
        IsExpertMode = _appSettings.ClientSettings.IsExpertMode;
        IsDeveloperMode = _appSettings.ClientSettings.IsDeveloperMode;
        IsDebugLogging = _appSettings.ClientSettings.IsDebugLogging;
        ReceivePreReleaseUpdates = _appSettings.ClientSettings.ReceivesPreReleaseUpdates(_updateService.IsPreReleaseInstalled);
        AskClientModeOnAppStart = _appSettings.ClientSettings.AskToSelectClientMode;
        await RefreshExtensionsSummaryAsync(cancellationToken);
    }

    [RelayCommand]
    private async Task ManageExtensions()
    {
        if (_extensionsClient is null || _agentDirectory is null)
        {
            return;
        }

        _logger.LogInformation("Opening the extension management dialog from Settings");
        var viewModel = new ExtensionsViewModel(
            _extensionsClient,
            _agentDirectory,
            _notifications,
            _loggerFactory.CreateLogger<ExtensionsViewModel>(),
            _appSettings);
        await this.ShowOverlayDialogAsync("Extensions", viewModel);
        await RefreshExtensionsSummaryAsync(CancellationToken.None);
    }

    partial void OnAskClientModeOnAppStartChanged(bool value)
    {
        _logger.LogInformation("Setting AskToSelectClientMode changed to {Value}", value);
        _appSettings.StartUpdate(s => s with { AskToSelectClientMode = value }, _logger);
    }

    partial void OnIsUpdatingChanged(bool value)
    {
        if (value)
        {
            IsUpdatePanelExpanded = true;
        }
    }

    partial void OnSelectedAppClientModeChanged(Option<ClientMode>? value)
    {
        if (value is null)
        {
            return;
        }

        _logger.LogInformation("Setting ClientMode changed to {Mode}", value.Value);
        _appSettings.StartUpdate(s => s with { Mode = value.Value }, _logger);
    }

    partial void OnSelectedAppElementThemeChanged(Option<ElementTheme>? value)
    {
        if (value is null || _appSettings.ClientSettings.ElementTheme == value.Value)
        {
            return;
        }

        _logger.LogInformation("Setting ElementTheme changed to {Theme}", value.Value);
        _appSettings.StartUpdate(s => s with { ElementTheme = value.Value }, _logger);
    }

    // Turning it off needs no question. Turning it on shows what it does first, and the switch goes back if the user declines:
    // the setting is only written once they agreed, so a declined switch never shows controls for even a moment.
    partial void OnIsExpertModeChanged(bool value)
    {
        if (_appSettings.ClientSettings.IsExpertMode == value)
        {
            return;
        }

        if (!value)
        {
            _logger.LogInformation("Expert mode turned off");
            _appSettings.StartUpdate(s => s with { IsExpertMode = false }, _logger);
            return;
        }

        _ = ConfirmExpertModeAsync();
    }

    private async Task ConfirmExpertModeAsync()
    {
        var agreed = false;
        _askingExpertMode = true;
        try
        {
            var confirm = new ConfirmViewModel(
                "Expert mode shows controls that can interrupt a print or change how the printer behaves, such as sending " +
                "G-code commands to it. Use them only if you know what they do. Turn Expert mode on?",
                "Turn on");
            agreed = await this.ShowOverlayDialogAsync("Expert mode", confirm) == true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not ask whether to turn Expert mode on");
        }
        finally
        {
            _askingExpertMode = false;
        }

        if (agreed && await TrySaveAsync(s => s with { IsExpertMode = true }, "Expert mode"))
        {
            _logger.LogInformation("Expert mode turned on");
        }

        // Whatever the answer and the save, the switch shows what the store holds now, which keeps a choice made while
        // this one was saving; unless the question has been asked again meanwhile.
        if (!_askingExpertMode)
        {
            IsExpertMode = _appSettings.ClientSettings.IsExpertMode;
        }
    }

    partial void OnIsDebugLoggingChanged(bool value)
    {
        if (_appSettings.ClientSettings.IsDebugLogging == value)
        {
            return;
        }

        _logger.LogInformation("Setting IsDebugLogging changed to {Value}", value);
        _appSettings.StartUpdate(s => s with { IsDebugLogging = value }, _logger);
    }

    // Like Expert mode: turning it on asks first, turning it off does not.
    partial void OnIsDeveloperModeChanged(bool value)
    {
        if (_appSettings.ClientSettings.IsDeveloperMode == value)
        {
            return;
        }

        if (!value)
        {
            _ = TurnDeveloperModeOffAsync();
            return;
        }

        _ = ConfirmDeveloperModeAsync();
    }

    // The developer extensions are unloaded only once the saved setting no longer allows them, so a failed save never
    // leaves them unloaded now but loaded again at the next start; the switch goes back on instead.
    private async Task TurnDeveloperModeOffAsync()
    {
        // The change applies before the first wait, so the Debug logging switch below finds it already off.
        var saving = TrySaveAsync(s => s with
        {
            IsDeveloperMode = false,
            IsDebugLogging = false,
            DeveloperExtensionsFolder = null,
            DeveloperExtensionsAgentId = null,
        }, "Developer mode");
        IsDebugLogging = false;
        var saved = await saving;
        OnPropertyChanged(nameof(ShowDebugLogging));
        if (!saved)
        {
            // What the store holds now, which keeps a choice made after this one while it was saving.
            if (!_askingDeveloperMode)
            {
                IsDeveloperMode = _appSettings.ClientSettings.IsDeveloperMode;
            }

            IsDebugLogging = _appSettings.ClientSettings.IsDebugLogging;
            return;
        }

        _logger.LogInformation("Developer mode turned off");

        // Turned on again while this was saving: the folder an agent has now may be the one chosen since.
        if (_appSettings.ClientSettings.IsDeveloperMode)
        {
            return;
        }

        await UnloadDeveloperExtensionsCommand.ExecuteAsync(null);
    }

    private async Task ConfirmDeveloperModeAsync()
    {
        var agreed = false;
        _askingDeveloperMode = true;
        try
        {
            var confirm = new ConfirmViewModel(
                "Developer mode lets OctaGrid load extensions straight from a folder, without asking you to approve them. " +
                "That code is not reviewed and can control your printers. Turn Developer mode on?",
                "Turn on");
            agreed = await this.ShowOverlayDialogAsync("Developer mode", confirm) == true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not ask whether to turn Developer mode on");
        }
        finally
        {
            _askingDeveloperMode = false;
        }

        if (agreed && await TrySaveAsync(s => s with { IsDeveloperMode = true }, "Developer mode"))
        {
            _logger.LogInformation("Developer mode turned on");
            OnPropertyChanged(nameof(ShowDebugLogging));
        }

        // As for Expert mode: the switch shows what the store holds now, whatever the answer and the save.
        if (!_askingDeveloperMode)
        {
            IsDeveloperMode = _appSettings.ClientSettings.IsDeveloperMode;
        }
    }

    // Clears the developer folder on every agent that has one, which also covers a folder given on the command line,
    // and says how many extensions that turned off.
    [RelayCommand]
    private async Task UnloadDeveloperExtensions(CancellationToken cancellationToken)
    {
        if (_extensionsClient is null || _agentDirectory is null)
        {
            return;
        }

        try
        {
            var turnedOff = 0;
            foreach (var agent in await _agentDirectory.GetAgentsAsync(cancellationToken))
            {
                if (!agent.CanManageExtensions
                    || await _extensionsClient.GetDeveloperFolderAsync(agent.Id, cancellationToken) is null)
                {
                    continue;
                }

                var extensions = await _extensionsClient.GetExtensionsAsync(agent.Id, cancellationToken);
                var result = await _extensionsClient.SetDeveloperFolderAsync(agent.Id, null, cancellationToken);
                if (result.Success)
                {
                    turnedOff += extensions.Count(e => e is
                    {
                        Source: Protocol.Extensions.ExtensionSource.Development,
                        State: Protocol.Extensions.ExtensionState.Loaded,
                    });
                }
                else
                {
                    _logger.LogWarning("Could not clear the developer folder of agent {AgentId}: {Message}", agent.Id, result.Message);
                    _notifications?.ShowError("Developer mode", result.Message);
                }
            }

            if (turnedOff > 0)
            {
                _notifications?.ShowInfo("Developer mode", turnedOff == 1
                    ? "1 developer extension was turned off."
                    : $"{turnedOff} developer extensions were turned off.");
            }

            await RefreshExtensionsSummaryAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to turn off the developer extensions");
            _notifications?.ShowError("Developer mode", "Could not turn off the developer extensions. Restart OctaGrid to unload them.");
        }
    }

    // Stores the choice and checks again, so the update on offer matches it. Turning pre-releases off never offers an
    // older stable version: the app stays on its version until a newer stable one ships.
    partial void OnReceivePreReleaseUpdatesChanged(bool value)
    {
        if (ReceivesPreReleases() == value)
        {
            return;
        }

        _logger.LogInformation("Setting ReceivePreReleaseUpdates changed to {Value}", value);

        // The update found before may be one the new choice excludes; forget it even if the next check fails.
        _appState.AvailableUpdate = null;
        AvailableUpdate = null;
        UpdateStatus = UpdateStatus.Idle;
        UpdateStatusText = "Check for updates";

        _ = SavePreReleaseChoiceAndCheckAsync(value);
    }

    private bool ReceivesPreReleases() => _appSettings.ClientSettings.ReceivesPreReleaseUpdates(_updateService.IsPreReleaseInstalled);

    // The check reads the choice from the settings, so it starts only once the choice is saved. A check already
    // running looks again for the new choice itself (CheckForUpdates).
    private async Task SavePreReleaseChoiceAndCheckAsync(bool value)
    {
        SetPreReleaseSaves(_preReleaseSaves + 1);
        bool saved;
        try
        {
            saved = await TrySaveAsync(s => s with { ReceivePreReleaseUpdates = value }, "Updates");
        }
        finally
        {
            SetPreReleaseSaves(_preReleaseSaves - 1);
        }

        if (!saved)
        {
            // A check run while the choice was saving may have found an update the choice that is kept excludes.
            if (ReceivesPreReleases() != value)
            {
                ReceivePreReleaseUpdates = ReceivesPreReleases();
                _appState.AvailableUpdate = null;
                AvailableUpdate = null;
                UpdateStatus = UpdateStatus.Idle;
                UpdateStatusText = "Check for updates";
            }

            return;
        }

        if (_updateService.IsUpdateSupported
            && CheckForUpdatesCommand.CanExecute(null))
        {
            await CheckForUpdatesCommand.ExecuteAsync(null);
        }
    }

    private void SetPreReleaseSaves(int count)
    {
        _preReleaseSaves = count;
        OnPropertyChanged(nameof(CanApplyUpdate));
        ApplyUpdateCommand.NotifyCanExecuteChanged();
    }

    partial void OnTransparencyEffectsChanged(bool value)
    {
        if (_appSettings.ClientSettings.TransparencyEffects == value)
        {
            return;
        }

        _logger.LogInformation("Setting TransparencyEffects changed to {Value}", value);
        _appSettings.StartUpdate(s => s with { TransparencyEffects = value }, _logger);
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_appSettings.ClientSettings.CloseToTray == value)
        {
            return;
        }

        _logger.LogInformation("Setting CloseToTray changed to {Value}", value);
        _appSettings.StartUpdate(s => s with { CloseToTray = value }, _logger);
    }

    partial void OnLaunchAtStartupChanged(bool value)
    {
        if (_appSettings.ClientSettings.LaunchAtStartup == value)
        {
            return;
        }

        _logger.LogInformation("Setting LaunchAtStartup changed to {Value}", value);
        _ = SaveAndApplyLaunchAtStartupAsync(value);
    }

    // Windows is asked only once the choice is saved: the app applies the saved choice again at every start, which
    // would undo a change Windows took but the settings did not.
    private async Task SaveAndApplyLaunchAtStartupAsync(bool enabled)
    {
        if (await TrySaveAsync(s => s with { LaunchAtStartup = enabled }, "Start with Windows"))
        {
            await ApplyLaunchAtStartupAsync(enabled, CancellationToken.None);
        }
        else
        {
            LaunchAtStartup = _appSettings.ClientSettings.LaunchAtStartup;
        }
    }

    private async Task ApplyLaunchAtStartupAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (!_startupLaunch.IsSupported)
        {
            return;
        }

        try
        {
            var state = await _startupLaunch.ApplyAsync(enabled, cancellationToken);
            LaunchAtStartupNote = StartupLaunchNote(enabled, state);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to change whether OctaGrid starts at sign-in");
            LaunchAtStartupNote = "Windows did not accept the change. Try again, or change it in Windows Settings > Apps > Startup.";
        }
    }

    internal static string? StartupLaunchNote(bool enabled, StartupLaunchState state) => (enabled, state) switch
    {
        (true, StartupLaunchState.DisabledByUser) => "Turned off in Windows. Turn OctaGrid on in Windows Settings > Apps > Startup.",
        (true, StartupLaunchState.DisabledByPolicy) => "Your organization's policy does not let OctaGrid start when you sign in.",
        (false, StartupLaunchState.EnabledByPolicy) => "Your organization's policy starts OctaGrid when you sign in.",
        _ => null
    };

    private async Task RefreshExtensionsSummaryAsync(CancellationToken cancellationToken)
    {
        if (_extensionsClient is null || _agentDirectory is null)
        {
            return;
        }

        try
        {
            // Totals over every agent: the same extension on two agents counts twice, as it is installed twice.
            var agents = await _agentDirectory.GetAgentsAsync(cancellationToken);
            var installed = 0;
            var active = 0;
            foreach (var agent in agents)
            {
                var extensions = await _extensionsClient.GetExtensionsAsync(agent.Id, cancellationToken);
                installed += extensions.Count;
                active += extensions.Count(e => e.State == Protocol.Extensions.ExtensionState.Loaded);
            }

            ExtensionsSummary = agents.Count == 0
                ? "No agent yet"
                : installed == 0
                    ? "No extensions installed"
                    : $"{installed} installed, {active} active";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to read the installed extensions");
        }
    }

    [RelayCommand]
    private void RestartApp() => _restarter?.Restart();

    [RelayCommand(CanExecute = nameof(HasReleaseNotes))]
    private void ShowReleaseNotes()
    {
        var notes = AvailableUpdate?.ReleaseNotes;
        if (string.IsNullOrWhiteSpace(notes))
        {
            return;
        }

        try
        {
            _releaseNotes?.Show(AvailableUpdate?.TargetVersion, notes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to show release notes");
        }
    }

    [RelayCommand]
    private async Task ShowSafetyDisclaimer()
    {
        _logger.LogInformation("Opening Safety Warning & Disclaimer dialog from Settings");
        var disclaimerViewModel = new SafetyDisclaimerViewModel(_loggerFactory.CreateLogger<SafetyDisclaimerViewModel>());
        var accepted = await this.ShowOverlayDialogAsync("Safety Warning & Disclaimer", disclaimerViewModel);
        if (accepted && !_appSettings.ClientSettings.IsSafetyDisclaimerAccepted)
        {
            await TrySaveAsync(s => s with { IsSafetyDisclaimerAccepted = true }, "Safety Warning & Disclaimer");
        }
    }

    // For a change the user just confirmed in a dialog: they are told when it could not be kept.
    private async Task<bool> TrySaveAsync(Func<ClientSettings, ClientSettings> update, string title)
    {
        try
        {
            await _appSettings.UpdateAsync(update);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the client settings");
            _notifications?.ShowError(title, "Could not save the setting. Try again.");
            return false;
        }
    }
}
