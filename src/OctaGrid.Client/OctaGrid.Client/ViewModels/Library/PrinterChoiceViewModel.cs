using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer offered as the target of a file, with the connector it is reached through.</summary>
public sealed record LibraryPrinterChoice(Guid PrinterId, string Name, string ConnectorName);

/// <summary>Asks which printer to send a file to.</summary>
public partial class PrinterChoiceViewModel : ViewModelBase, IDialogParticipant<LibraryPrinterChoice>, IDismissibleDialog
{
    public PrinterChoiceViewModel(IReadOnlyList<LibraryPrinterChoice> printers)
    {
        Printers = printers;
        Selected = printers.Count > 0 ? printers[0] : null;
    }

    public IReadOnlyList<LibraryPrinterChoice> Printers { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial LibraryPrinterChoice? Selected { get; set; }

    private bool CanConfirm() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => this.ReturnResultFromOverlayDialog(Selected);

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}
