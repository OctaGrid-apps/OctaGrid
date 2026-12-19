using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>Asks for one line of text, such as a name. The result is null when the user cancels.</summary>
public partial class TextPromptViewModel : ViewModelBase, IDialogParticipant<string>, IDismissibleDialog
{
    public TextPromptViewModel(string label, string confirmText, string text = "")
    {
        Label = label;
        ConfirmText = confirmText;
        Text = text;
    }

    public string Label { get; }

    public string ConfirmText { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Text { get; set; }

    private bool CanConfirm() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => this.ReturnResultFromOverlayDialog(Text.Trim());

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}
