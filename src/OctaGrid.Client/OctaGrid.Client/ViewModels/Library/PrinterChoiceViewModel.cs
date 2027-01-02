using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OctaGrid.Client.Contracts;
using OctaGrid.Client.Services;
using OctaGrid.Protocol.Printers;

namespace OctaGrid.Client.ViewModels;

/// <summary>A printer offered as the target of a file, with the connector it is reached through.</summary>
public sealed record LibraryPrinterChoice(Guid PrinterId, string Name, string ConnectorName)
{
    /// <summary>The printers of a workspace whose connector takes a file of this name.</summary>
    internal static async Task<IReadOnlyList<LibraryPrinterChoice>> ForFileAsync(
        IPrintersClient printers, ConnectorCatalog connectors, Guid workspaceId, string fileName, CancellationToken cancellationToken)
    {
        var all = await printers.GetPrintersListAsync(workspaceId, new GetPrintersQuery(null), cancellationToken);
        return all
            .Select(p => (Printer: p, Connector: connectors.Find(p.AgentId, p.ConnectorId)))
            .Where(p => p.Connector?.AcceptsUpload(fileName) == true)
            .Select(p => new LibraryPrinterChoice(p.Printer.Id, p.Printer.Name, p.Connector!.DisplayName))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}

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
