using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// Sets the type and colour of the filament in one slot. It saves while it is open, so a refusal is shown in the form and
/// keeps what the user entered. The result is true when it saved.
/// </summary>
public partial class EditFilamentViewModel : ViewModelBase, IDialogParticipant<bool>, IDismissibleDialog
{
    private readonly ILogger _logger;
    private readonly INotificationService? _notifications;
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly Guid _printerId;
    private readonly FilamentSlot _slot;

    /// <param name="printerId">The printer.</param>
    /// <param name="slot">The slot as the user sees it.</param>
    /// <param name="types">The types the printer's connector can set.</param>
    /// <param name="printerCommands">Sends the change to the printer.</param>
    /// <param name="logger">Logs a save that failed unexpectedly.</param>
    /// <param name="notifications">Shows a warning that outlives the dialog.</param>
    public EditFilamentViewModel(
        Guid printerId, FilamentSlot slot, IReadOnlyList<string> types, IPrinterCommandsClient printerCommands, ILogger logger,
        INotificationService? notifications = null)
    {
        _printerId = printerId;
        _slot = slot;
        _printerCommands = printerCommands;
        _logger = logger;
        _notifications = notifications;

        // A type that is not in the list can stay, so that only the colour changes.
        Types = slot.Type is { } type && !types.Contains(type) ? [type, .. types] : types;
        Type = slot.Type;
        Swatches = new ActionColorPickerViewModel(slot.Color, Palette);
        Color = slot.Color ?? string.Empty;
        Swatches.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ActionColorPickerViewModel.Selected) && Swatches.Hex is { } hex)
            {
                Color = hex;
            }
        };
    }

    /// <summary>Common filament colours.</summary>
    public static IReadOnlyList<ActionColorChoice> Palette { get; } =
    [
        new("FFFFFF", "White"),
        new("161616", "Black"),
        new("8E9089", "Grey"),
        new("D32F2F", "Red"),
        new("FF6A13", "Orange"),
        new("F4C430", "Yellow"),
        new("00AE42", "Green"),
        new("00B1B7", "Teal"),
        new("0A5CC4", "Blue"),
        new("5E43B7", "Purple"),
        new("F55A74", "Pink"),
        new("7D4B32", "Brown"),
        new("E8DBB7", "Beige"),
    ];

    public IReadOnlyList<string> Types { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? Type { get; set; }

    public ActionColorPickerViewModel Swatches { get; }

    /// <summary>The colour as typed, with or without a leading "#".</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyPropertyChangedFor(nameof(Hex))]
    public partial string Color { get; set; }

    /// <summary>The colour as six hex digits; null while what is typed is none.</summary>
    public string? Hex => Color.Trim().TrimStart('#') is var hex && PrinterActionRules.IsColor(hex) ? hex.ToUpperInvariant() : null;

    /// <summary>The printer's state now, kept up to date while the dialog is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial UniversalPrinterState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsChangingFilament { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Note), nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsBusy { get; private set; }

    public bool CanEdit => !IsBusy;

    /// <summary>Why the last save was refused; null before one was.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    /// <summary>Why the filament cannot be set now; null when nothing is in the way.</summary>
    public string? Note => this switch
    {
        { IsBusy: true } => "Waiting for the printer to answer.",
        { IsChangingFilament: true } => "The printer is changing filament.",
        { State: UniversalPrinterState.Printing or UniversalPrinterState.Paused } => "The filament cannot be changed during a print.",
        { State: UniversalPrinterState.Preparing } => "The printer is preparing a print.",
        { State: UniversalPrinterState.Error } => "The printer reports an error.",
        { State: UniversalPrinterState.Offline or UniversalPrinterState.Connecting } => "The printer is not connected.",
        _ => null,
    };

    private bool IsChanged => Type != _slot.Type || !string.Equals(Hex, _slot.Color, StringComparison.OrdinalIgnoreCase);

    bool IDismissibleDialog.CanDismiss => !IsBusy;

    bool IDismissibleDialog.HasUnsavedChanges => IsChanged || (Hex is null && !string.IsNullOrWhiteSpace(Color));

    void IDismissibleDialog.Dismiss() => Cancel();

    partial void OnColorChanged(string value) =>
        Swatches.Selected = Swatches.Choices.FirstOrDefault(c => string.Equals(c.Hex, Hex, StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(false);

    private bool CanSave() => !IsBusy && !IsChangingFilament && MotionRules.CanMoveIn(State) && Type is not null && Hex is not null && IsChanged;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (Hex is not { } hex)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var edit = new FilamentEdit(_slot.Id!, Type == _slot.Type ? null : Type, hex, _slot.Type, _slot.Color);
            await _printerCommands.EditFilamentAsync(_printerId, edit, CancellationToken.None);
        }
        catch (UnconfirmedCommandException ex)
        {
            // The slot may hold the new filament already, so saving again from here could only be refused.
            _notifications?.ShowWarning("Check the filament", ex.Message);
        }
        catch (ConflictException)
        {
            ErrorMessage = "The filament in this slot has changed. Close this window and open it again to see the change.";
            return;
        }
        catch (AppException ex)
        {
            ErrorMessage = ex.Message;
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not set the filament in slot {SlotId} of printer {PrinterId}", _slot.Id, _printerId);
            ErrorMessage = "Something went wrong. Try again.";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        this.ReturnResultFromOverlayDialog(true);
    }
}
