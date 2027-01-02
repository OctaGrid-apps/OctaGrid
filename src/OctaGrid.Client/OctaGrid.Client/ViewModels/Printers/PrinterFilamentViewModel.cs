using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models;

namespace OctaGrid.Client.ViewModels;

/// <summary>Opens the dialog that sets the filament in a slot, from the Filament card of the printer page.</summary>
public partial class PrinterFilamentViewModel : ViewModelBase, IDialogParticipant
{
    private readonly PrinterStatusWidget _item;
    private readonly ILogger<PrinterFilamentViewModel> _logger;
    private readonly INotificationService? _notifications;
    private readonly IPrinterCommandsClient _printerCommands;
    private readonly IReadOnlyList<string> _types;

    public PrinterFilamentViewModel(
        PrinterStatusWidget item, bool isSupported, IReadOnlyList<string> types, IPrinterCommandsClient printerCommands,
        ILogger<PrinterFilamentViewModel> logger, INotificationService? notifications = null)
    {
        _item = item;
        IsSupported = isSupported;
        _types = types;
        _printerCommands = printerCommands;
        _logger = logger;
        _notifications = notifications;
    }

    /// <summary>Whether the printer's connector can set filament.</summary>
    public bool IsSupported { get; }

    [RelayCommand]
    private async Task Edit(FilamentSlot slot)
    {
        if (slot.Id is null || _item.FilamentUnits.FirstOrDefault(u => u.Slots.Contains(slot)) is not { } unit)
        {
            return;
        }

        var dialog = new EditFilamentViewModel(_item.Id, slot, _types, _printerCommands, _logger, _notifications);
        Follow(null, new PropertyChangedEventArgs(null));
        _item.PropertyChanged += Follow;
        try
        {
            await this.ShowOverlayDialogAsync(unit.Slots.Count > 1 ? $"{unit.Name}, slot {slot.Number}" : unit.Name, dialog);
        }
        finally
        {
            _item.PropertyChanged -= Follow;
        }

        void Follow(object? sender, PropertyChangedEventArgs e)
        {
            dialog.State = _item.State;
            dialog.IsChangingFilament = _item.IsChangingFilament;
        }
    }
}
