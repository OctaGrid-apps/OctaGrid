using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Client.Models;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>The settings of receiving files from slicers, and what to enter in the slicer.</summary>
public partial class SlicerSettingsViewModel : ViewModelBase
{
    private const int MinPort = 1024;
    private const int MaxPort = 65535;

    private readonly ILogger<SlicerSettingsViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly ISlicerReceiver? _receiver;
    private readonly IAppSettingsStore _settings;

    public SlicerSettingsViewModel(
        IAppSettingsStore settings,
        ISlicerReceiver? receiver = null,
        INotificationService? notifications = null,
        ILogger<SlicerSettingsViewModel>? logger = null)
    {
        _settings = settings;
        _receiver = receiver;
        _notifications = notifications;
        _logger = logger ?? NullLogger<SlicerSettingsViewModel>.Instance;
        WeakReferenceMessenger.Default.Register<SlicerReceiverChanged>(this, static (recipient, _) => ((SlicerSettingsViewModel)recipient).ShowStatus());
        Load();
    }

    public bool IsSupported => _receiver is not null;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>The port as typed; saved once it is a valid one.</summary>
    [ObservableProperty]
    public partial string Port { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? PortError { get; private set; }

    public string PortDescription => PortError ?? "Change it only if another program uses this port. Enter the new address in the slicer afterwards.";

    /// <summary>The address to enter in the slicer; null while nothing is listening.</summary>
    public string? Address => _receiver?.Status.Address;

    public string? ApiKey => _receiver?.Status.ApiKey;

    public string StatusText => _receiver?.Status switch
    {
        { Error: { } error } => error,
        { Address: not null } => "Upload from a slicer on this computer. The files wait in the Library until you choose what happens with them.",
        _ => "Lets slicers that can upload to OctoPrint send files to OctaGrid.",
    };

    internal void Load()
    {
        IsEnabled = _settings.ClientSettings.ReceiveSlicerFiles;
        Port = _settings.ClientSettings.SlicerPort.ToString(CultureInfo.InvariantCulture);
        ShowStatus();
    }

    [RelayCommand]
    private async Task RenewApiKey(CancellationToken cancellationToken)
    {
        try
        {
            await _receiver!.RenewApiKeyAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not create a new API key for slicers");
            _notifications?.ShowError("API key", "Could not create a new key. Try again.");
        }
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (_settings.ClientSettings.ReceiveSlicerFiles != value)
        {
            _ = SaveAsync(s => s with { ReceiveSlicerFiles = value });
        }
    }

    partial void OnPortChanged(string value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < MinPort or > MaxPort)
        {
            PortError = $"Enter a port from {MinPort} to {MaxPort}.";
            return;
        }

        PortError = null;
        if (_settings.ClientSettings.SlicerPort != port)
        {
            _ = SaveAsync(s => s with { SlicerPort = port });
        }
    }

    partial void OnPortErrorChanged(string? value) => OnPropertyChanged(nameof(PortDescription));

    private async Task SaveAsync(Func<ClientSettings, ClientSettings> update)
    {
        try
        {
            await _settings.UpdateAsync(update);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the client settings");
            _notifications?.ShowError("Slicers", "Could not save the setting. Try again.");

            // What the store holds now, which keeps a choice made while this one was saving.
            Load();
        }
    }

    private void ShowStatus()
    {
        OnPropertyChanged(nameof(Address));
        OnPropertyChanged(nameof(ApiKey));
        OnPropertyChanged(nameof(StatusText));
    }
}
