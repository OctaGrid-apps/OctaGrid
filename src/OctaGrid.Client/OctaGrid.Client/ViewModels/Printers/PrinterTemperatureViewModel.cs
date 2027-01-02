using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>Setting the target of one heater at a time, in the flyout of its tile on the printer page.</summary>
public partial class PrinterTemperatureViewModel : ViewModelBase
{
    private readonly ILogger<PrinterTemperatureViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly Guid _printerId;

    // Changes whenever a flyout opens or closes, so a late answer can tell that it is not about the one open now.
    private int _edit;

    public PrinterTemperatureViewModel(
        Guid printerId, bool isSupported, IPrinterCommandsClient printerCommands,
        ILogger<PrinterTemperatureViewModel> logger, INotificationService? notifications = null)
    {
        _printerId = printerId;
        IsSupported = isSupported;
        _printerCommands = printerCommands;
        _logger = logger;
        _notifications = notifications;
    }

    /// <summary>Raised when the printer took the target sent from the flyout still open, so the flyout can close.</summary>
    public event EventHandler? Accepted;

    /// <summary>Whether the printer's connector can set temperatures.</summary>
    public bool IsSupported { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(SetCommand), nameof(TurnOffCommand))]
    public partial UniversalPrinterState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(SetCommand), nameof(TurnOffCommand))]
    public partial bool IsChangingFilament { get; set; }

    /// <summary>The heater being edited; null while no flyout is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Range))]
    [NotifyCanExecuteChangedFor(nameof(SetCommand), nameof(TurnOffCommand))]
    public partial TemperatureTileViewModel? Tile { get; private set; }

    /// <summary>The target as typed.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetCommand))]
    public partial string Input { get; set; } = string.Empty;

    /// <summary>Whether a command awaits the printer's answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(SetCommand), nameof(TurnOffCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>The temperatures the heater may be set to; 0 turns it off.</summary>
    public string Range => $"0 to {Tile?.MaxTarget} °C";

    /// <summary>Why a target cannot be set now, or what cannot be done while printing; null when nothing is in the way.</summary>
    public string? Note => this switch
    {
        { IsBusy: true } => "Waiting for the printer to answer.",
        { IsChangingFilament: true } => "The printer is changing filament.",
        { State: UniversalPrinterState.Printing } => "A heater cannot be turned off while printing.",
        { State: UniversalPrinterState.Preparing } => "The printer is preparing a print.",
        { State: UniversalPrinterState.Error } => "The printer reports an error.",
        { State: UniversalPrinterState.Offline or UniversalPrinterState.Connecting } => "The printer is not connected.",
        _ => null,
    };

    /// <summary>Starts editing a heater, from the target it has now.</summary>
    public void Edit(TemperatureTileViewModel tile)
    {
        ArgumentNullException.ThrowIfNull(tile);

        _edit++;
        Tile = tile;
        Input = tile.Target is { } target and > 0 ? target.ToString("0", CultureInfo.InvariantCulture) : string.Empty;
        Error = null;
    }

    /// <summary>Ends editing. A command on its way still runs, and its failure is then shown as a notification.</summary>
    public void Close()
    {
        _edit++;
        Tile = null;
    }

    partial void OnTileChanged(TemperatureTileViewModel? oldValue, TemperatureTileViewModel? newValue)
    {
        oldValue?.PropertyChanged -= OnTilePropertyChanged;
        newValue?.PropertyChanged += OnTilePropertyChanged;
    }

    private void OnTilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TemperatureTileViewModel.MaxTarget))
        {
            OnPropertyChanged(nameof(Range));
            SetCommand.NotifyCanExecuteChanged();
            TurnOffCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanSet => Typed is { } celsius && CanSend(celsius);

    private bool CanTurnOff => CanSend(0);

    private int? Typed =>
        int.TryParse(Input.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var celsius) ? celsius : null;

    [RelayCommand(CanExecute = nameof(CanSet))]
    private Task Set(CancellationToken cancellationToken) =>
        Typed is { } celsius ? SendAsync(celsius, cancellationToken) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanTurnOff))]
    private Task TurnOff(CancellationToken cancellationToken) => SendAsync(0, cancellationToken);

    private bool CanSend(int celsius) =>
        !IsBusy && !IsChangingFilament && TemperatureRules.CanSetIn(State, celsius) && TemperatureRules.IsAllowed(celsius, Tile?.MaxTarget);

    private async Task SendAsync(int celsius, CancellationToken cancellationToken)
    {
        if (Tile is not { } tile)
        {
            return;
        }

        var edit = _edit;
        IsBusy = true;
        Error = null;
        try
        {
            await _printerCommands.SetTemperatureAsync(_printerId, tile.SensorId, celsius, cancellationToken);
            if (_edit == edit)
            {
                Accepted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Setting a temperature of printer {PrinterId} was cancelled", _printerId);
        }
        catch (UnconfirmedCommandException ex) when (_edit != edit)
        {
            _notifications?.ShowWarning($"{tile.Label} temperature was not confirmed", ex.Message);
        }
        catch (AppException ex)
        {
            ShowFailure(tile, edit, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set a temperature of printer {PrinterId}", _printerId);
            ShowFailure(tile, edit, "Something went wrong. Try again.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowFailure(TemperatureTileViewModel tile, int edit, string message)
    {
        if (_edit == edit)
        {
            Error = message;
        }
        else
        {
            _notifications?.ShowError($"{tile.Label} temperature not set", message);
        }
    }
}
