using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Services;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer offered for a position.</summary>
/// <param name="PrinterId">The printer.</param>
/// <param name="Name">Its name.</param>
/// <param name="Details">What tells it from others: where it is now and what it prints.</param>
public sealed record PlacePrinterOption(Guid PrinterId, string Name, string Details);

/// <summary>Asks which printer to put in an empty position.</summary>
public partial class PlacePrinterChoiceViewModel : ViewModelBase, IDialogParticipant<PlacePrinterOption>, IDismissibleDialog
{
    private readonly IReadOnlyList<PlacePrinterOption> _all;

    public PlacePrinterChoiceViewModel(IReadOnlyList<PlacePrinterOption> printers)
    {
        _all = printers;
        Printers = printers;
    }

    [ObservableProperty]
    public partial IReadOnlyList<PlacePrinterOption> Printers { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial PlacePrinterOption? Selected { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    partial void OnSearchChanged(string value)
    {
        var text = value.Trim();
        Printers = _all
            .Where(p => p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || p.Details.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .ToList();

        // Enter then takes the only one left, without leaving the search box.
        Selected = Printers.Count == 1 ? Printers[0] : null;
    }

    private bool CanConfirm() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => this.ReturnResultFromOverlayDialog(Selected);

    [RelayCommand]
    private void Cancel() => this.ReturnResultFromOverlayDialog(null);

    void IDismissibleDialog.Dismiss() => Cancel();
}
