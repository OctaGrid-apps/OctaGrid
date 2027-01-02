using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>Homing and moving a printer by hand, on its page.</summary>
public partial class PrinterMotionViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly Guid _printerId;

    public PrinterMotionViewModel(Guid printerId, bool isSupported, IPrinterCommandsClient printerCommands, ILogger logger)
    {
        _printerId = printerId;
        IsSupported = isSupported;
        _printerCommands = printerCommands;
        _logger = logger;
    }

    /// <summary>Whether the printer's connector can move it.</summary>
    public bool IsSupported { get; }

    public IReadOnlyList<double> Steps => MotionRules.Steps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove), nameof(CanMoveZ))]
    [NotifyCanExecuteChangedFor(nameof(HomeCommand), nameof(MoveCommand))]
    public partial UniversalPrinterState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove), nameof(CanMoveZ))]
    [NotifyCanExecuteChangedFor(nameof(HomeCommand), nameof(MoveCommand))]
    public partial bool IsChangingFilament { get; set; }

    /// <summary>Whether a command awaits the printer's answer; the pad is disabled meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove), nameof(CanMoveZ))]
    [NotifyCanExecuteChangedFor(nameof(HomeCommand), nameof(MoveCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveZ))]
    [NotifyCanExecuteChangedFor(nameof(MoveCommand))]
    public partial double Step { get; set; } = 1;

    public bool CanMove => !IsBusy && !IsChangingFilament && MotionRules.CanMoveIn(State);

    public bool CanMoveZ => CanMove && MotionRules.IsAllowed(MotionAxis.Z, Step);

    [RelayCommand(CanExecute = nameof(CanMove))]
    private Task Home(CancellationToken cancellationToken) =>
        RunAsync(() => _printerCommands.HomePrinterAsync(_printerId, cancellationToken));

    /// <param name="direction">The axis and the sign, such as <c>X+</c> or <c>Z-</c>.</param>
    /// <param name="cancellationToken">Stops waiting for the printer.</param>
    [RelayCommand(CanExecute = nameof(CanRunMove))]
    private Task Move(string direction, CancellationToken cancellationToken)
    {
        var (axis, distance) = Parse(direction);
        return RunAsync(() => _printerCommands.MovePrinterAsync(_printerId, axis, distance, cancellationToken));
    }

    private bool CanRunMove(string? direction) =>
        direction is not null && CanMove && MotionRules.IsAllowed(Parse(direction).Axis, Step);

    private (MotionAxis Axis, double Distance) Parse(string direction) =>
        (Enum.Parse<MotionAxis>(direction[..1]), direction[1] == '-' ? -Step : Step);

    private async Task RunAsync(Func<Task> send)
    {
        IsBusy = true;
        try
        {
            await send();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to move printer {PrinterId}", _printerId);
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
