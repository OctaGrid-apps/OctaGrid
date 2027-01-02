using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Models;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>Extruding and retracting filament through the active nozzle by hand, on the printer's page.</summary>
public partial class PrinterExtrusionViewModel : ViewModelBase
{
    private readonly bool _isSupported;
    private readonly ILogger<PrinterExtrusionViewModel> _logger;
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly Guid _printerId;

    public PrinterExtrusionViewModel(
        Guid printerId, bool isSupported, IPrinterCommandsClient printerCommands, ILogger<PrinterExtrusionViewModel> logger)
    {
        _printerId = printerId;
        _isSupported = isSupported;
        _printerCommands = printerCommands;
        _logger = logger;
    }

    /// <summary>
    /// Whether this printer can do it: its connector can and it reported a nozzle that can. Stays true while the printer is
    /// offline or switches nozzles, so that the buttons do not come and go.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(ExtrudeCommand), nameof(RetractCommand))]
    public partial UniversalPrinterState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(ExtrudeCommand), nameof(RetractCommand))]
    public partial bool IsChangingFilament { get; set; }

    /// <summary>Whether a command awaits the printer's answer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(ExtrudeCommand), nameof(RetractCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>The nozzle the filament moves through; null when there is none or more than one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(ExtrudeCommand), nameof(RetractCommand))]
    public partial MainTemperature? Nozzle { get; set; }

    /// <summary>The nozzle and the length of one press.</summary>
    public string Title => $"{(Nozzle is { } nozzle ? $"{nozzle.Label} · " : string.Empty)}{ExtrusionRules.DistanceMm} mm";

    /// <summary>Why the buttons are off; null when they are on, or during a filament change, which the card itself shows.</summary>
    public string? Note => this switch
    {
        { IsBusy: true } => "Waiting for the printer to answer.",
        { IsChangingFilament: true } => null,
        { State: UniversalPrinterState.Printing } => "Pause the print first.",
        { State: UniversalPrinterState.Preparing } => "The printer is preparing a print.",
        { State: UniversalPrinterState.Error } => "The printer reports an error.",
        { State: UniversalPrinterState.Offline or UniversalPrinterState.Connecting } => "The printer is not connected.",
        { Nozzle: null } => "No single nozzle is active.",
        { Nozzle.Sensor: var sensor } => TemperatureNote(sensor),
    };

    private bool CanExtrude =>
        !IsBusy && !IsChangingFilament && ExtrusionRules.CanExtrudeIn(State) && Nozzle is { } nozzle && ExtrusionRules.IsHotEnough(nozzle.Sensor);

    [RelayCommand(CanExecute = nameof(CanExtrude))]
    private Task Extrude(CancellationToken cancellationToken) => SendAsync(ExtrusionRules.DistanceMm, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanExtrude))]
    private Task Retract(CancellationToken cancellationToken) => SendAsync(-ExtrusionRules.DistanceMm, cancellationToken);

    partial void OnNozzleChanged(MainTemperature? value) =>
        IsAvailable |= _isSupported && value?.Sensor.MinExtrudeTemperature is not null;

    private static string? TemperatureNote(TemperatureSensor nozzle)
    {
        if (ExtrusionRules.RequiredTemperature(nozzle) is not { } required)
        {
            return "This nozzle cannot extrude right now.";
        }

        if (nozzle.Current is not { } current)
        {
            return "The nozzle's temperature is not known.";
        }

        if (ExtrusionRules.IsHotEnough(nozzle))
        {
            return null;
        }

        return nozzle.Target >= nozzle.MinExtrudeTemperature
            ? string.Create(CultureInfo.CurrentCulture, $"Still heating ({current:0} of {nozzle.Target:0} °C).")
            : string.Create(CultureInfo.CurrentCulture, $"Heat the nozzle to at least {required:0} °C first.");
    }

    private async Task SendAsync(int distanceMm, CancellationToken cancellationToken)
    {
        if (Nozzle is not { } nozzle)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _printerCommands.ExtrudeFilamentAsync(_printerId, nozzle.Sensor.Id, distanceMm, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to move filament of printer {PrinterId}", _printerId);
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
