using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// The camera card of the printer page. The camera is off until the user enables it for the printer; that choice is kept
/// on this device. Nothing connects to the camera while it is off, is shown in its own window, or the card is out of sight.
/// </summary>
public partial class PrinterCameraViewModel : ViewModelBase
{
    private readonly ApplicationState? _appState;
    private readonly IPrinterCommandsClient _commands;
    private readonly ILogger _logger;
    private readonly Guid _printerId;
    private readonly Func<string> _printerName;
    private readonly IAppSettingsStore _settings;
    private readonly CancellationTokenSource _stop = new();
    private readonly ICameraWindows? _windows;

    /// <param name="printerName">The printer's name now, for the window's title.</param>
    /// <param name="windows">Shows the camera in a window; without it the card does not offer one.</param>
    /// <param name="appState">Tells when the app is out of sight.</param>
    public PrinterCameraViewModel(
        Guid printerId,
        Func<string> printerName,
        IPrinterCommandsClient commands,
        IAppSettingsStore settings,
        ILogger logger,
        ICameraWindows? windows = null,
        ApplicationState? appState = null,
        TimeProvider? time = null)
    {
        _printerId = printerId;
        _printerName = printerName;
        _commands = commands;
        _settings = settings;
        _logger = logger;
        _windows = windows;
        _appState = appState;
        Picture = new CameraPictureViewModel(printerId, commands, logger, time);
        settings.SettingsChanged += OnSettingsChanged;
        settings.ChangeTakenBack += OnSettingsChanged;
        windows?.Changed += OnWindowsChanged;
        appState?.PropertyChanged += OnAppStateChanged;
        Update();
    }

    public CameraPictureViewModel Picture { get; }

    /// <summary>Whether the printer has a camera that can be shown. False until the printer said so.</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; private set; }

    /// <summary>Whether the tab with the card is the one shown.</summary>
    [ObservableProperty]
    public partial bool IsTabShown { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenWindow), nameof(IsShownHere))]
    public partial bool IsEnabled { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenWindow), nameof(IsShownHere))]
    public partial bool IsInWindow { get; private set; }

    public bool CanOpenWindow => _windows is not null && IsShownHere;

    /// <summary>The card itself shows the picture.</summary>
    public bool IsShownHere => IsEnabled && !IsInWindow;

    /// <summary>Asks the printer for its camera, when it is not known yet. Does not connect to the camera.</summary>
    public async Task LoadAsync()
    {
        if (IsAvailable || _stop.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var camera = await _commands.GetCameraAsync(_printerId, _stop.Token);
            if (!_stop.IsCancellationRequested)
            {
                // Only ever set: a request that started earlier may answer last.
                IsAvailable |= camera is not null;
                Update();
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
        }
        catch (AppException ex)
        {
            // Asked again when the state of the printer changes.
            _logger.LogDebug("Printer {PrinterId} did not say whether it has a camera: {Reason}", _printerId, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Asking printer {PrinterId} for its camera failed", _printerId);
        }
    }

    /// <summary>Stops the picture and stops following the app. A camera window stays open.</summary>
    public void Stop()
    {
        _stop.Cancel();
        _settings.SettingsChanged -= OnSettingsChanged;
        _settings.ChangeTakenBack -= OnSettingsChanged;
        _windows?.Changed -= OnWindowsChanged;
        _appState?.PropertyChanged -= OnAppStateChanged;
        Picture.IsRunning = false;
    }

    [RelayCommand]
    private void Enable() => SetEnabled(true);

    [RelayCommand]
    private void Disable() => SetEnabled(false);

    [RelayCommand]
    private void OpenWindow() => _windows?.Open(_printerId, _printerName());

    [RelayCommand]
    private void BringBack() => _windows?.Close(_printerId);

    private void SetEnabled(bool enabled)
    {
        _settings.StartUpdate(
            s => s.EnabledCameras.Contains(_printerId) == enabled
                ? s
                : s with { EnabledCameras = enabled ? [.. s.EnabledCameras, _printerId] : [.. s.EnabledCameras.Where(id => id != _printerId)] },
            _logger);
        Update();
    }

    // Also when the choice to enable it could not be saved and was taken back.
    partial void OnIsEnabledChanged(bool value)
    {
        if (!value)
        {
            _windows?.Close(_printerId);
        }
    }

    partial void OnIsTabShownChanged(bool value) => Update();

    private void OnSettingsChanged(object? sender, ClientSettings settings) => Update();

    private void OnWindowsChanged(object? sender, EventArgs e) => Update();

    private void OnAppStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ApplicationState.IsInBackground))
        {
            Update();
        }
    }

    private void Update()
    {
        IsEnabled = _settings.ClientSettings.EnabledCameras.Contains(_printerId);
        IsInWindow = _windows?.IsOpen(_printerId) == true;
        Picture.IsRunning = IsAvailable && IsShownHere && IsTabShown && _appState?.IsInBackground != true && !_stop.IsCancellationRequested;
    }
}
