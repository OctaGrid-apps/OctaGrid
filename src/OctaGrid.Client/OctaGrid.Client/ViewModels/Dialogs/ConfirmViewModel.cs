using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>
/// A question with a confirm button and a cancel button. The result is true when the user confirms. With a warning, it is
/// shown as one and the confirm button is marked dangerous.
/// </summary>
public partial class ConfirmViewModel(string message, string confirmText, string? warning = null, string cancelText = "Cancel") : ViewModelBase, IDialogParticipant<bool>, IDismissibleDialog
{
    public string Message => message;

    public bool HasMessage => !string.IsNullOrWhiteSpace(message);

    public string ConfirmText => confirmText;

    public string CancelText => cancelText;

    public string? Warning => warning;

    public bool HasWarning => warning is not null;

    [RelayCommand]
    private void Confirm() => this.ReturnResultFromOverlayDialog(true);

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(false);

    void IDismissibleDialog.Dismiss() => Cancel();
}
