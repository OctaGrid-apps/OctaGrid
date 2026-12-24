using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using OctaGrid.Client.Services;
using OctaGrid.Extensions.Models.Exceptions;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

// Clearing what is saved about actions the printer no longer offers, from edit mode.
public partial class PrinterActionsViewModel
{
    private int _removedRequest;

    /// <summary>Shows the removed actions and asks whether to clear what is saved about them. Replaced in tests.</summary>
    internal Func<string, RemovedActionsViewModel, Task<bool>> AskToClearRemoved { get; set; }

    /// <summary>
    /// The user may clear what is saved about removed actions: it arranges the actions, and a customization it takes away
    /// had set their danger and states.
    /// </summary>
    private bool CanClearRemoved => _permissions.CanManagePrinters && _permissions.CanSendCommands;

    /// <summary>How many actions the printer no longer offers still have something saved, as read in edit mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemovedActions), nameof(RemovedActionsNotice))]
    public partial int RemovedCount { get; private set; }

    public bool HasRemovedActions => IsEditing && CanClearRemoved && RemovedCount > 0;

    public string RemovedActionsNotice => RemovedCount == 1
        ? "1 removed action still has saved settings"
        : $"{RemovedCount} removed actions still have saved settings";

    /// <summary>Shows or hides the removed actions as the user's permissions change, until <see cref="StopFollowingPermissions"/>.</summary>
    internal void FollowPermissions() => _permissions.Changed += OnPermissionsChanged;

    internal void StopFollowingPermissions() => _permissions.Changed -= OnPermissionsChanged;

    private void OnPermissionsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(HasRemovedActions));
        _ = RefreshRemovedAsync();
    }

    private async Task RefreshRemovedAsync()
    {
        if (!IsEditing || !CanClearRemoved)
        {
            return;
        }

        var request = ++_removedRequest;
        try
        {
            var removed = await _commands.GetMissingPrinterActionsAsync(_printerId, CancellationToken.None);
            if (request == _removedRequest)
            {
                RemovedCount = removed.Actions.Count;
            }
        }
        catch (Exception ex)
        {
            // Nobody asked for this read, and arranging the actions works without it.
            _logger.LogWarning(ex, "Failed to read the removed actions of printer {PrinterId}", _printerId);
        }
    }

    [RelayCommand]
    private async Task ReviewRemovedActions()
    {
        if (!CanClearRemoved)
        {
            return;
        }

        try
        {
            var removed = await _commands.GetMissingPrinterActionsAsync(_printerId, CancellationToken.None);
            if (removed.Actions.Count > 0 && await AskToClearRemoved("Clear settings of removed actions?", new RemovedActionsViewModel(removed.Actions)))
            {
                await _commands.ClearMissingPrinterActionsAsync(_printerId, removed.Actions.Select(a => a.ActionId).ToList(), removed.PrinterVersion, CancellationToken.None);
                _savedChanges++;
                Refresh();
            }
        }
        catch (ConflictException)
        {
            _notifications?.ShowError("Nothing was cleared", "The printer's actions changed in the meantime. Review them again.");
        }
        catch (AppException ex)
        {
            _notifications?.ShowError("Nothing was cleared", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear the removed actions of printer {PrinterId}", _printerId);
            _notifications?.ShowError("Nothing was cleared", "Something went wrong. Try again.");
        }

        await RefreshRemovedAsync();
    }

    private async Task<bool> ShowRemovedAsync(string title, RemovedActionsViewModel dialog) =>
        await this.ShowOverlayDialogAsync(title, dialog);
}
